using HarmonyLib;
using MelonLoader;
using MyBhapticsTactsuit;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Events;
using Il2CppInterop.Runtime;

using Il2CppSchellGames.Spectre.Assets.Scripts.InputManagement;
using Il2CppSchellGames.Spectre.Assets.Scripts.InputManagement.VRHandInputStates;
using Il2CppSchellGames.Spectre.Assets.Scripts.Interactables;
using Il2CppSchellGames.Spectre.Assets.Scripts.Interactables.Player;
using Il2CppSchellGames.Spectre.Assets.Scripts.Interactables.Player.States;
using Il2CppSchellGames.Spectre.Assets.Scripts.Interactables.Player.States.Data;
using Il2CppSchellGames.Spectre.Assets.Scripts.Interactables.Properties;
using Il2CppSchellGames.Spectre.Assets.Scripts.Interactables.SharedStates;
using Il2CppSchellGames.Spectre.Assets.Scripts.Interactables.CarLevel.Cannon;
using Il2CppSchellGames.Spectre.Assets.Scripts.Interactables.CarLevel.GearShifterStates;
using Il2CppSchellGames.Spectre.Assets.Scripts.Interactables.CarLevel.GasPedal;
using Il2CppSchellGames.Spectre.Assets.Scripts.Interactables.CarLevel.CarEngine;
using Il2CppSchellGames.Spectre.Assets.Scripts.Interactables.CarLevel.PlaneHull;
using Il2CppSchellGames.Spectre.Assets.Scripts.Interactables.SubLevel.FlareGun;
using Il2CppSchellGames.Spectre.Assets.Scripts.Interactables.WindowLevel.VirusVat;
using Il2CppSchellGames.Spectre.Assets.Scripts.Interactables.WindowLevel.BreakableWindow;
using Il2CppSchellGames.Spectre.Assets.Scripts.Interactables.HunterLodgeLevel.CrossbowBear;
using Il2CppSchellGames.Spectre.Assets.Scripts.Interactables.TrainLevel.ArmoredCarAssassin;
using Il2CppSchellGames.Spectre.Assets.Scripts.Interactables.TrainLevel.PlaneAssassin;
using Il2CppSchellGames.Spectre.Assets.Scripts.Interactables.SpaceLevel;
using Il2CppSchellGames.Spectre.Assets.Scripts.Levels;
using Il2CppSG.GlobalEvents;

[assembly: MelonInfo(typeof(IExpectYouToDie_bhaptics.IExpectYouToDie_bhaptics), "IExpectYouToDie_bhaptics", IExpectYouToDie_bhaptics.IExpectYouToDie_bhaptics.ModVersion, "Florian Fahrenberger")]
[assembly: AssemblyVersion(IExpectYouToDie_bhaptics.IExpectYouToDie_bhaptics.ModVersion)]
[assembly: AssemblyFileVersion(IExpectYouToDie_bhaptics.IExpectYouToDie_bhaptics.ModVersion)]
[assembly: MelonGame("Schell Games", "IEYTD")]
// Patches are applied one by one in OnInitializeMelon, so a single missing method
// (game update) doesn't take all the other effects down with it.
[assembly: HarmonyDontPatchAll]

// Hooks are based on TrevTV's original IEYTD bHaptics integration (GPL-3.0):
// https://github.com/TrevTV/IEYTD-bHapticsIntegration

namespace IExpectYouToDie_bhaptics
{
    public class IExpectYouToDie_bhaptics : MelonMod
    {
        public const string ModVersion = "1.0.0";

        public static TactsuitVR tactsuitVr;

        // What each hand is currently / was last holding (GameObject names)
        public static string leftHandObject = "";
        public static string rightHandObject = "";
        public static string lastLeftHandObject = "";
        public static string lastRightHandObject = "";

        // How many frames a damage effect (keyed by its death text) has been active
        private static readonly Dictionary<string, int> damageRepeats = new Dictionary<string, int>();
        private static readonly System.Random random = new System.Random();
        private static bool carMoving = false;

        // The two hand inputs (captured from the grab hooks) and whether each holds something via telekinesis
        private static VRHandInput leftHandInput = null;
        private static VRHandInput rightHandInput = null;
        private static bool tkLeft = false;
        private static bool tkRight = false;

        private static DateTime nextHandSearch = DateTime.MinValue;

        // Gas: next time a cough may play
        private static DateTime nextCough = DateTime.MinValue;

        private static MelonPreferences_Entry<bool> logEvents;

        public override void OnInitializeMelon()
        {
            var category = MelonPreferences.CreateCategory("IExpectYouToDie_bhaptics");
            logEvents = category.CreateEntry("LogHapticEvents", false, "Log every played bHaptics event and what triggered it (for debugging)");
            TactsuitVR.LogEvents = logEvents.Value;

            // the startup heartbeat is played by TactsuitVR as soon as the bHaptics Player is connected
            tactsuitVr = new TactsuitVR();
            ApplyPatches();
        }

        private void ApplyPatches()
        {
            int ok = 0, failed = 0;
            foreach (Type type in typeof(IExpectYouToDie_bhaptics).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (type.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0) continue;
                try
                {
                    HarmonyInstance.CreateClassProcessor(type).Patch();
                    ok++;
                }
                catch (Exception e)
                {
                    failed++;
                    LoggerInstance.Warning($"Could not apply {type.Name}: {e.Message}");
                }
            }
            LoggerInstance.Msg($"Applied {ok} patches, {failed} failed.");
        }

        public override void OnUpdate()
        {
            ProcessDamageHaptics();
            if (carMoving) PlayIfNotPlaying("Driving");
            FindHands();
            UpdateTelekinesis(false);
            UpdateTelekinesis(true);
        }

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            carMoving = false;
            if (tkLeft) StopTelekinesis(false);
            if (tkRight) StopTelekinesis(true);
            tkLeft = tkRight = false;
            leftHandInput = rightHandInput = null;
            damageRepeats.Clear();
            tactsuitVr.StopThreads();

            if (sceneName == "SpaceLevel") SetupEndLaserFlash();
        }

        #region Helpers

        // Log what triggered something (hook fired, filtered out, ...), only when logging is enabled
        public static void Debug(string msg)
        {
            if (TactsuitVR.LogEvents) MelonLogger.Msg("[hook] " + msg);
        }

        private static void PlayIfNotPlaying(string key, float intensity = 1.0f, float duration = 1.0f)
        {
            if (tactsuitVr.IsPlaying(key)) return;
            tactsuitVr.PlaybackHaptics(key, intensity, duration);
        }

        // Telekinesis: checked every frame instead of relying on single hooks, because a hand can get into
        // TK mode in several ways (grab at a distance, or push a held item away) and the TK state's own
        // pick-up/drop calls don't cover all of them.
        private static void RememberHand(VRHandInput hand)
        {
            if (hand == null) return;
            if (hand.PlayerHand == Hand.Left) leftHandInput = hand;
            else if (hand.PlayerHand == Hand.Right) rightHandInput = hand;
        }

        // Fallback if no grab hook has fired yet: look for the hand inputs in the scene (at most once a second)
        private static void FindHands()
        {
            if (leftHandInput != null && rightHandInput != null) return;
            if (DateTime.UtcNow < nextHandSearch) return;
            nextHandSearch = DateTime.UtcNow.AddSeconds(1);
            try
            {
                foreach (var hand in UnityEngine.Object.FindObjectsOfType<VRHandInput>()) RememberHand(hand);
            }
            catch { }
        }

        private static bool IsHoldingWithTK(VRHandInput hand, out string details)
        {
            details = "";
            if (hand == null || !hand) return false;
            bool picked = hand.objectPicked;
            bool localGrab = hand.isInLocalGrab;
            bool tkState = false;
            try
            {
                var state = hand.GetCurrentState();
                tkState = state != null && state.TryCast<VRHandTKState>() != null;
            }
            catch { }
            details = $"objectPicked {picked}, isInLocalGrab {localGrab}, TK state {tkState}";
            return picked && tkState && !localGrab;
        }

        private static void UpdateTelekinesis(bool isRight)
        {
            VRHandInput hand = isRight ? rightHandInput : leftHandInput;
            bool holding;
            string details;
            try { holding = IsHoldingWithTK(hand, out details); }
            catch
            {
                // hand object went away (scene change)
                if (isRight) rightHandInput = null; else leftHandInput = null;
                holding = false;
                details = "hand lost";
            }

            bool wasHolding = isRight ? tkRight : tkLeft;
            if (holding != wasHolding)
            {
                if (isRight) tkRight = holding; else tkLeft = holding;
                Debug($"Telekinesis {(holding ? "start" : "stop")} with {(isRight ? "right" : "left")} hand ({details})");
                if (!holding) StopTelekinesis(isRight);
            }
            if (holding) PlayTelekinesis(isRight);
        }

        // Uses Telekinesis_L/_R if they exist in the bHaptics project, otherwise Trev's arm vibration at low intensity.
        private static string TelekinesisKey(bool isRight, out float intensity)
        {
            intensity = 1.0f;
            string key = isRight ? "Telekinesis_R" : "Telekinesis_L";
            if (tactsuitVr.HasEvent(key)) return key;
            intensity = 0.4f;
            return isRight ? "Vibrate_R" : "Vibrate_L";
        }

        private static void PlayTelekinesis(bool isRight)
        {
            string key = TelekinesisKey(isRight, out float intensity);
            // re-trigger shortly before the pattern ends, so the loop has no gap
            if (tactsuitVr.IsPlayingTimed(key, 30)) return;
            tactsuitVr.PlaybackHaptics(key, intensity, 1.0f, false);
        }

        private static void StopTelekinesis(bool isRight)
        {
            tactsuitVr.StopHapticFeedback(isRight ? "Telekinesis_R" : "Telekinesis_L");
            tactsuitVr.StopHapticFeedback(isRight ? "Vibrate_R" : "Vibrate_L");
        }

        private static bool IsLeft(Component input) => input != null && input.name.Contains("Left");

        private static void ArmVibrate(bool isRight, float intensity = 1.0f)
            => tactsuitVr.PlaybackHaptics(isRight ? "Vibrate_R" : "Vibrate_L", intensity);

        // Like Trev's mod: pick a random pattern out of a numbered group (Prefix_1 .. Prefix_n).
        private static readonly Dictionary<string, string[]> variants = new Dictionary<string, string[]>
        {
            { "Cough", new string[] { "Cough_1", "Cough_2" } },
            { "HeadShot", new string[] { "HeadShot_1", "HeadShot_2", "HeadShot_3", "HeadShot_4" } },
            { "BeeSting", new string[] { "BeeSting_1", "BeeSting_2", "BeeSting_3", "BeeSting_4", "BeeSting_5", "BeeSting_6", "BeeSting_7", "BeeSting_8", "BeeSting_9", "BeeSting_10", "BeeSting_11", "BeeSting_12", "BeeSting_13", "BeeSting_14", "BeeSting_15", "BeeSting_16", "BeeSting_17", "BeeSting_18", "BeeSting_19", "BeeSting_20" } },
            { "Radioactivity", new string[] { "Radioactivity_1", "Radioactivity_2", "Radioactivity_3", "Radioactivity_4", "Radioactivity_5", "Radioactivity_6", "Radioactivity_7", "Radioactivity_8" } },
            { "Fire", new string[] { "Fire_1", "Fire_2" } },
        };

        private static string RandomVariant(string prefix)
        {
            if (variants.TryGetValue(prefix, out string[] names) && names.Length > 0)
                return names[random.Next(names.Length)];
            return prefix;
        }

        private static bool AnyVariantPlaying(string prefix)
        {
            if (variants.TryGetValue(prefix, out string[] names) && names.Length > 0)
            {
                foreach (string name in names) if (tactsuitVr.IsPlaying(name)) return true;
                return false;
            }
            return tactsuitVr.IsPlaying(prefix);
        }

        private static void PlayRandom(string prefix, bool onlyIfNonePlaying = false, float intensity = 1.0f)
        {
            if (onlyIfNonePlaying && AnyVariantPlaying(prefix)) return;
            tactsuitVr.PlaybackHaptics(RandomVariant(prefix), intensity);
        }

        public static void Explode(Explosive explosiveProperty, bool ambient = false, bool headAndArms = true)
        {
            // stun grenades are handled by the Stun hook
            if (explosiveProperty != null && explosiveProperty.stun) return;

            tactsuitVr.PlaybackHaptics(ambient ? "AmbientExplosion" : "StunGrenade");
            if (headAndArms)
            {
                float intensity = ambient ? 0.5f : 1.0f;
                tactsuitVr.PlaybackHaptics("Explosion_Head", intensity);
                tactsuitVr.PlaybackHaptics("Explosion_Arms", intensity);
            }
        }

        #endregion

        #region Hands / Grabbing (used to know which hand does what)

        [HarmonyPatch(typeof(VRHandInput), "AttachObject")]
        public class bhaptics_AttachObject
        {
            [HarmonyPrefix]
            public static void Prefix(VRHandInput __instance, AttachEntity entity)
            {
                RememberHand(__instance);
                if (entity == null) return;
                if (__instance.PlayerHand == Hand.Left) { lastLeftHandObject = leftHandObject; leftHandObject = entity.name; }
                else if (__instance.PlayerHand == Hand.Right) { lastRightHandObject = rightHandObject; rightHandObject = entity.name; }
            }
        }

        [HarmonyPatch(typeof(VRHandInput), "DetachObject")]
        public class bhaptics_DetachObject
        {
            [HarmonyPrefix]
            public static void Prefix(VRHandInput __instance)
            {
                RememberHand(__instance);
                if (__instance.PlayerHand == Hand.Left) { lastLeftHandObject = leftHandObject; leftHandObject = ""; }
                else if (__instance.PlayerHand == Hand.Right) { lastRightHandObject = rightHandObject; rightHandObject = ""; }
            }
        }

        [HarmonyPatch(typeof(VRHandInput), "PickObject")]
        public class bhaptics_PickObject
        {
            [HarmonyPrefix]
            public static void Prefix(VRHandInput __instance, PickUpEntity entity)
            {
                RememberHand(__instance);
                if (entity == null) return;
                if (__instance.PlayerHand == Hand.Left) leftHandObject = entity.name;
                else if (__instance.PlayerHand == Hand.Right) rightHandObject = entity.name;
            }
        }

        [HarmonyPatch(typeof(VRHandInput), "DropObject")]
        public class bhaptics_DropObject
        {
            [HarmonyPrefix]
            public static void Prefix(VRHandInput __instance)
            {
                RememberHand(__instance);
                if (__instance.PlayerHand == Hand.Left) leftHandObject = "";
                else if (__instance.PlayerHand == Hand.Right) rightHandObject = "";
            }
        }

        #endregion

        #region Generic: Weapons and tools

        private static void GunFire(GunState gun, VRInput vrInput)
        {
            // Use() is also called on an empty gun or mid-animation, so only count real shots
            if (gun.animationComponent.isPlaying || gun.currentAmmo <= 0)
            {
                Debug($"Gun Use() ignored (animation playing: {gun.animationComponent.isPlaying}, ammo: {gun.currentAmmo})");
                return;
            }
            tactsuitVr.PlaybackHaptics(IsLeft(vrInput) ? "Pistol_small_L" : "Pistol_small_R");
        }

        [HarmonyPatch(typeof(HandGunState), "Use")]
        public class bhaptics_HandGunFire
        {
            [HarmonyPrefix]
            public static void Prefix(HandGunState __instance, VRInput vrInput) => GunFire(__instance, vrInput);
        }

        [HarmonyPatch(typeof(FlareGunState), "Use")]
        public class bhaptics_FlareGunFire
        {
            [HarmonyPrefix]
            public static void Prefix(FlareGunState __instance, VRInput vrInput) => GunFire(__instance, vrInput);
        }

        [HarmonyPatch(typeof(SwitchBladeState), "Use")]
        public class bhaptics_SwitchBlade
        {
            [HarmonyPostfix]
            public static void Postfix(VRInput vrInput) => ArmVibrate(!IsLeft(vrInput));
        }

        #endregion

        #region Generic: Player state

        [HarmonyPatch(typeof(PlayerAliveState), "Stun")]
        public class bhaptics_Stun
        {
            [HarmonyPostfix]
            public static void Postfix(PlayerAliveState __instance)
            {
                float duration = 1.0f;
                try
                {
                    var data = __instance._data;
                    var curve = data.stunBlurCurve;
                    duration = curve.keys[curve.length - 1].time + 5f;
                }
                catch { }
                tactsuitVr.PlaybackHaptics("StunGrenade", 0.75f, duration);
            }
        }

        [HarmonyPatch(typeof(PlayerAliveState), "DeathByExplosion")]
        public class bhaptics_DeathByExplosion
        {
            [HarmonyPostfix]
            public static void Postfix(Explosive explosiveProperty) => Explode(explosiveProperty);
        }

        [HarmonyPatch(typeof(PlayerAliveState), "WearEntity")]
        public class bhaptics_WearEntity
        {
            [HarmonyPostfix]
            public static void Postfix(ActiveInteractableEntity entity, Transform joint)
            {
                if (entity == null) return;
                string name = entity.name;
                if (name.Contains("Hat") || name.Contains("Helmet")) tactsuitVr.PlaybackHaptics("WearHat");
                else if (name.Contains("EarPiece")) tactsuitVr.PlaybackHaptics(joint != null && joint.name.Contains("Left") ? "Earpiece_L" : "Earpiece_R");
                else if (name.Contains("XRay")) tactsuitVr.PlaybackHaptics("WearGoggles");
            }
        }

        [HarmonyPatch(typeof(PlayerAliveState), "Eat")]
        public class bhaptics_Eat
        {
            // Trev only logged this one; plays a simple "Eating" pattern now
            [HarmonyPostfix]
            public static void Postfix() => tactsuitVr.PlaybackHaptics("Eating");
        }

        [HarmonyPatch(typeof(PlayerAliveState), "DoDeath")]
        public class bhaptics_DoDeath
        {
            [HarmonyPostfix]
            public static void Postfix(PlayerDamageData killingBlow)
            {
                if (killingBlow != null)
                {
                    damageRepeats.Remove(killingBlow.name);
                    Debug($"Player died: {DamageDescription(killingBlow)}");
                }
                carMoving = false;
                tactsuitVr.StopThreads();
            }
        }

        [HarmonyPatch(typeof(InteractableEntityState), "DoExplode")]
        public class bhaptics_AmbientExplosion
        {
            [HarmonyPrefix]
            public static void Prefix(InteractableEntityState __instance)
            {
                try
                {
                    var player = LevelManager.Instance.playerEntity;
                    float distance = (player.transform.position - __instance.transform.position).magnitude;
                    // within the radius, the player dies and DeathByExplosion takes over
                    if (distance > __instance.GetData().explosive.radius) Explode(null, true);
                }
                catch { }
            }
        }

        #endregion

        #region Generic: Damage over time (polled, like Trev did)

        // The game now has localized death texts (deathTextKey), so deathText alone may not match
        // Trev's English strings anymore. Match on deathText, the text key name and the asset name.
        private static string DamageDescription(PlayerDamageData data)
        {
            string key = "";
            try { if (data.deathTextKey != null) key = data.deathTextKey.name; } catch { }
            return $"name '{data.name}', deathText '{data.deathText}', textKey '{key}'";
        }

        private static string DamageCategory(PlayerDamageData data)
        {
            string text = DamageDescription(data).ToLower();
            if (text.Contains("electr")) return "Electrocution";
            if (text.Contains("radioactiv") || text.Contains("radiation")) return "Radioactivity";
            if (text.Contains("drown") || text.Contains("suffoc")) return "Suffocation";
            if (text.Contains("bee")) return "Bees";
            if (text.Contains("fire") || text.Contains("burn")) return "Fire";
            if (text.Contains("neurotoxin") || text.Contains("virus") || text.Contains("poison") || text.Contains("gas") || text.Contains("toxic")) return "Gas";
            if (text.Contains("guard") || text.Contains("laser") || text.Contains("impale")) return "HeadDamage";
            if (text.Contains("armored") || text.Contains("plane") || text.Contains("shot")) return "Shot";
            if (text.Contains("explo") || text.Contains("destruct") || text.Contains("void")) return "Explosion";
            return "Unknown";
        }

        [HarmonyPatch(typeof(PlayerEntity), "ApplyDamageEffect")]
        public class bhaptics_ApplyDamageEffect
        {
            [HarmonyPostfix]
            public static void Postfix(PlayerDamageData effect)
            {
                if (effect == null) return;
                Debug($"Damage effect applied: {DamageDescription(effect)} -> category {DamageCategory(effect)}");
            }
        }

        [HarmonyPatch(typeof(PlayerEntity), "RemoveDamageEffect")]
        public class bhaptics_RemoveDamageEffect
        {
            [HarmonyPostfix]
            public static void Postfix(PlayerDamageData effect)
            {
                if (effect == null) return;
                damageRepeats.Remove(effect.name);
                Debug($"Damage effect removed: {DamageDescription(effect)}");
            }
        }

        private static void ProcessDamageHaptics()
        {
            PlayerDamageData data;
            try
            {
                var effects = LevelManager.Instance?.playerEntity?.DamageEffects;
                if (effects == null || effects.Count == 0) return;
                data = effects[0];
            }
            catch { return; }
            if (!data) return;

            string id = data.name;
            damageRepeats.TryGetValue(id, out int repeats);
            damageRepeats[id] = ++repeats;

            switch (DamageCategory(data))
            {
                case "HeadDamage":
                    PlayIfNotPlaying("HeadVibrate");
                    break;
                case "Gas":
                    if (repeats < 5) break;
                    // Pace the coughs instead of playing one right after the other
                    if (DateTime.UtcNow >= nextCough && !AnyVariantPlaying("Cough"))
                    {
                        PlayRandom("Cough");
                        tactsuitVr.PlaybackHaptics("CoughHead_1");
                        nextCough = DateTime.UtcNow.AddMilliseconds(random.Next(2500, 5000));
                    }
                    PlayIfNotPlaying("HeartbeatFast");
                    break;
                case "Shot":
                    PlayRandom("HeadShot", true);
                    break;
                case "Bees":
                    if (repeats == 1) MelonCoroutines.Start(BeeStingDeath());
                    break;
                case "Explosion":
                    if (repeats == 1) Explode(null);
                    break;
                case "Electrocution":
                    if (repeats == 1) MelonCoroutines.Start(DoElectrocution());
                    break;
                case "Radioactivity":
                    PlayRandom("Radioactivity", true);
                    PlayIfNotPlaying("HeartbeatFast");
                    break;
                case "Suffocation":
                    if (repeats == 1) MelonCoroutines.Start(DoSuffocation(data.damageRate));
                    break;
                case "Fire":
                    if (repeats == 1) Explode(null);
                    PlayRandom("Fire", true);
                    PlayIfNotPlaying("HeartbeatFast");
                    break;
                default:
                    if (repeats == 1) Debug($"No haptics mapped for damage effect: {DamageDescription(data)}");
                    break;
            }
        }

        private static IEnumerator DoSuffocation(float damageRate)
        {
            int seconds = damageRate > 0f ? (int)Math.Ceiling(1f / damageRate) : 5;
            for (int i = 0; i < seconds; i++)
            {
                tactsuitVr.PlaybackHaptics("Suffocation_Sternum", 0.5f);
                tactsuitVr.PlaybackHaptics("Suffocation");
                yield return new WaitForSeconds(1f);
            }
        }

        private static IEnumerator BeeStingDeath()
        {
            yield return new WaitForSeconds(3f);
            for (int i = 0; i < 175; i++)
            {
                PlayRandom("BeeSting");
                yield return new WaitForSeconds(0.05f);
            }
        }

        private static IEnumerator DoElectrocution()
        {
            tactsuitVr.PlaybackHaptics("Electrocution_L");
            tactsuitVr.PlaybackHaptics("Electrocution_R");
            yield return new WaitForSeconds(0.1f);
            while (tactsuitVr.IsPlaying("Electrocution_R")) yield return new WaitForSeconds(0.01f);
            tactsuitVr.PlaybackHaptics("Electrocution_Vest", 0.75f);
        }

        #endregion



        #region Friendly Skies (car level)

        [HarmonyPatch(typeof(GearShiftingState), "OnCompoundTriggerEnterInvoked")]
        public class bhaptics_GearChange
        {
            [HarmonyPostfix]
            public static void Postfix(Collider collider)
            {
                if (collider == null || collider.name != "Collider_GS") return;
                ArmVibrate(leftHandObject != "GearShifterCollider");
            }
        }

        [HarmonyPatch(typeof(Cannon), "Launch")]
        public class bhaptics_CannonLaunch
        {
            [HarmonyPrefix]
            public static void Prefix(Cannon __instance)
            {
                var entity = __instance._entityToBeLaunched;
                bool firing = __instance._firing;
                if (entity == null || firing) return;
                ArmVibrate(lastRightHandObject == "Shared_Interactives_SpyCar_Cannon_FireLever");
            }
        }

        [HarmonyPatch(typeof(PlaneHullEntity), "CargoDoorOpen")]
        public class bhaptics_CargoDoorOpen
        {
            [HarmonyPostfix]
            public static void Postfix() => Explode(null);
        }

        [HarmonyPatch(typeof(GasPedalActiveState), "TurnOn")]
        public class bhaptics_GasPedalOn
        {
            [HarmonyPostfix]
            public static void Postfix() => carMoving = true;
        }

        [HarmonyPatch(typeof(GasPedalActiveState), "TurnOff")]
        public class bhaptics_GasPedalOff
        {
            [HarmonyPostfix]
            public static void Postfix() => carMoving = false;
        }

        [HarmonyPatch(typeof(CarEngine), "PerformOnAction")]
        public class bhaptics_CarIgnition
        {
            [HarmonyPostfix]
            public static void Postfix() => tactsuitVr.PlaybackHaptics("CarIgnition");
        }

        #endregion

        #region Squeaky Clean (window level)

        [HarmonyPatch(typeof(VirusRocketState), "PlayWinFX")]
        public class bhaptics_NeutralizedVirus
        {
            [HarmonyPostfix]
            public static void Postfix(VirusRocketState __instance)
            {
                if (__instance._virusNeutralized)
                    tactsuitVr.PlaybackHaptics("NeutralizeExplosion");
            }
        }

        [HarmonyPatch(typeof(BreakableWindowState), "OnBreakOrShot")]
        public class bhaptics_GlassBreak
        {
            [HarmonyPrefix]
            public static void Prefix() => tactsuitVr.PlaybackHaptics("GlassBreaking");
        }

        #endregion

        #region Winter Break (hunting lodge)

        [HarmonyPatch(typeof(BearAttackState), "OnExplosionImpact")]
        public class bhaptics_BearExplosion
        {
            [HarmonyPostfix]
            public static void Postfix() => tactsuitVr.PlaybackHaptics("BearExplosion");
        }

        #endregion

        #region First Class (train level)

        [HarmonyPatch(typeof(ArmoredCarAssassinState), "NeutralizeArmoredCar")]
        public class bhaptics_NeutralizeArmoredCar
        {
            [HarmonyPostfix]
            public static void Postfix() => tactsuitVr.PlaybackHaptics("TankExplosion");
        }

        [HarmonyPatch(typeof(PlaneAssassinState), "OnPlaneDestroyed")]
        public class bhaptics_PlaneDestroyed
        {
            [HarmonyPrefix]
            public static void Prefix() => tactsuitVr.PlaybackHaptics("TankExplosion");
        }

        [HarmonyPatch(typeof(Animation), "CrossFade", new Type[] { typeof(string) })]
        public class bhaptics_TrainStop
        {
            [HarmonyPrefix]
            public static void Prefix(Animation __instance, string animation)
            {
                if (animation == "TrainStopAnimation" && __instance.gameObject.name == "EnvironmentRotationRoot")
                    tactsuitVr.PlaybackHaptics("TrainStop");
            }
        }

        #endregion

        #region Seat of Power (vault level)

        [HarmonyPatch(typeof(CompoundTrigger), "OnTriggerEnter")]
        public class bhaptics_Seatbelt
        {
            [HarmonyPrefix]
            public static void Prefix(CompoundTrigger __instance, Collider other)
            {
                if (__instance.name == "HarnessLockedTrigger" && __instance.targetCollider == other)
                    tactsuitVr.PlaybackHaptics("Seatbelt");
            }
        }

        #endregion

        #region Death Engine (space level)

        // The final blinding flash isn't driven through LaserBlindingFlash.Flash() by the game,
        // so (like Trev) hook a call into its global event listener.
        private static void SetupEndLaserFlash()
        {
            try
            {
                GameObject obj = GameObject.Find("/OutroEvents/Space_OutroFX_P/EndBlindingFlash");
                if (obj == null) return;
                var listener = obj.GetComponent<GlobalEventListener>();
                var flash = obj.GetComponent<LaserBlindingFlash>();
                if (listener == null || flash == null) return;
                listener.Response.AddListener(DelegateSupport.ConvertDelegate<UnityAction>(new Action(flash.Flash)));
            }
            catch (Exception e) { MelonLogger.Warning("Could not set up end laser flash: " + e.Message); }
        }

        [HarmonyPatch(typeof(LaserBlindingFlash), "Flash")]
        public class bhaptics_LaserFlash
        {
            [HarmonyPrefix]
            public static bool Prefix(LaserBlindingFlash __instance)
            {
                switch (__instance.name)
                {
                    case "LaserBlindingFlash":
                        tactsuitVr.PlaybackHaptics("DeathEngineExplode");
                        return true;
                    case "EndBlindingFlash":
                        // our own listener call: haptics only, don't run the flash a second time
                        tactsuitVr.PlaybackHaptics("DeathEngineExplode");
                        return false;
                }
                return true;
            }
        }

        #endregion
    }
}
