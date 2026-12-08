using HarmonyLib;
using MelonLoader;
using MyBhapticsTactsuit;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Events;

using SchellGames.Spectre.Assets.Scripts.InputManagement;
using SchellGames.Spectre.Assets.Scripts.Interactables;
using SchellGames.Spectre.Assets.Scripts.Interactables.Player;
using SchellGames.Spectre.Assets.Scripts.Interactables.Player.States;
using SchellGames.Spectre.Assets.Scripts.Interactables.Player.States.Data;
using SchellGames.Spectre.Assets.Scripts.Interactables.Properties;
using SchellGames.Spectre.Assets.Scripts.Interactables.SharedStates;
using SchellGames.Spectre.Assets.Scripts.Interactables.CarLevel.Cannon;
using SchellGames.Spectre.Assets.Scripts.Interactables.CarLevel.PlaneHull;
using SchellGames.Spectre.Assets.Scripts.Interactables.SubLevel.FlareGun;
using SchellGames.Spectre.Assets.Scripts.Interactables.WindowLevel.VirusVat;
using SchellGames.Spectre.Assets.Scripts.Interactables.WindowLevel.BreakableWindow;
using SchellGames.Spectre.Assets.Scripts.Interactables.HunterLodgeLevel.CrossbowBear;
using SchellGames.Spectre.Assets.Scripts.Interactables.TrainLevel.ArmoredCarAssassin;
using SchellGames.Spectre.Assets.Scripts.Interactables.TrainLevel.PlaneAssassin;
using SchellGames.Spectre.Assets.Scripts.Interactables.SpaceLevel;
using SchellGames.Spectre.Assets.Scripts.Levels;
using SG.GlobalEvents;

[assembly: MelonInfo(typeof(IExpectYouToDie_bhaptics.IExpectYouToDie_bhaptics), "IExpectYouToDie_bhaptics", "1.0.0", "Florian Fahrenberger")]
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

        public override void OnInitializeMelon()
        {
            tactsuitVr = new TactsuitVR();
            tactsuitVr.PlaybackHaptics("HeartBeat");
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
        }

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            carMoving = false;
            damageRepeats.Clear();
            tactsuitVr.StopThreads();

            if (sceneName == "SpaceLevel") SetupEndLaserFlash();
        }

        #region Helpers

        private static void PlayIfNotPlaying(string key, float intensity = 1.0f, float duration = 1.0f)
        {
            if (tactsuitVr.IsPlaying(key)) return;
            tactsuitVr.PlaybackHaptics(key, intensity, duration);
        }

        private static bool IsLeft(Component input) => input != null && input.name.Contains("Left");

        private static void ArmVibrate(bool isRight, float intensity = 1.0f)
            => tactsuitVr.PlaybackHaptics(isRight ? "Vibrate_R" : "Vibrate_L", intensity);

        private static void RandomHit(string key, float intensity = 1.0f)
        {
            // stands in for Trev's "random clip out of several" — same pattern, random position on the vest
            float angle = (float)random.NextDouble() * 360f;
            float shift = (float)random.NextDouble() - 0.5f;
            tactsuitVr.PlayBackHit(key, angle, shift);
        }

        public static void Explode(Explosive explosiveProperty, bool ambient = false, bool headAndArms = true)
        {
            // stun grenades are handled by the Stun hook
            if (explosiveProperty != null && explosiveProperty.stun) return;

            tactsuitVr.PlaybackHaptics(ambient ? "AmbientExplosion" : "Explosion");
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
                if (__instance.PlayerHand == Hand.Left) leftHandObject = "";
                else if (__instance.PlayerHand == Hand.Right) rightHandObject = "";
            }
        }

        #endregion

        #region Generic: Weapons and tools

        private static void GunFire(GunState gun, VRInput vrInput)
        {
            // Use() is also called on an empty gun or mid-animation, so only count real shots
            if (gun.animationComponent.isPlaying || gun.currentAmmo <= 0) return;
            tactsuitVr.GunRecoil(!IsLeft(vrInput));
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

        [HarmonyPatch]
        public class bhaptics_SwitchBlade
        {
            // SwitchBladeState isn't public, so it is resolved by name
            public static MethodBase TargetMethod()
                => AccessTools.Method("SchellGames.Spectre.Assets.Scripts.Interactables.SharedStates.SwitchBladeState:Use");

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
                    var data = Traverse.Create(__instance).Field("_data").GetValue<PlayerAliveStateData>();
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
                if (killingBlow != null) damageRepeats[killingBlow.deathText] = 0;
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

        private static void ProcessDamageHaptics()
        {
            PlayerDamageData data;
            try
            {
                data = LevelManager.Instance.playerEntity.DamageEffects[0];
            }
            catch { return; }
            if (!data) return;

            string deathText = data.deathText;
            damageRepeats.TryGetValue(deathText, out int repeats);
            damageRepeats[deathText] = ++repeats;

            switch (deathText)
            {
                case "Hostile Guard":
                case "Laser Blast":
                case "Impaled":
                    PlayIfNotPlaying("HeadVibrate");
                    break;
                case "Neurotoxin":
                case "Virus Outbreak":
                case "Poison Gas":
                    if (repeats < 5) break;
                    PlayIfNotPlaying("Cough");
                    PlayIfNotPlaying("HeartBeatFast");
                    break;
                case "Armored Car":
                case "Shot by Plane":
                    if (!tactsuitVr.IsPlaying("BulletHit")) RandomHit("BulletHit");
                    break;
                case "Bees":
                    if (repeats == 1) MelonCoroutines.Start(BeeStingDeath());
                    break;
                case "Self Destruct":
                case "Void of Space":
                case "Explosion":
                    if (repeats == 1) Explode(null);
                    break;
                case "Electrocution":
                    if (repeats == 1) MelonCoroutines.Start(DoElectrocution());
                    break;
                case "Radioactivity":
                    PlayIfNotPlaying("Radioactivity");
                    PlayIfNotPlaying("HeartBeatFast");
                    break;
                case "Drowned":
                case "Suffocation":
                    if (repeats == 1) MelonCoroutines.Start(DoSuffocation(data.damageRate));
                    break;
                case "Fire":
                    if (repeats == 1) Explode(null);
                    PlayIfNotPlaying("Fire");
                    PlayIfNotPlaying("HeartBeatFast");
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
                RandomHit("BeeSting");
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

        [HarmonyPatch]
        public class bhaptics_GearChange
        {
            public static MethodBase TargetMethod()
                => AccessTools.Method("SchellGames.Spectre.Assets.Scripts.Interactables.CarLevel.GearShifterStates.GearShiftingState:OnCompoundTriggerEnterInvoked");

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
                var t = Traverse.Create(__instance);
                var entity = t.Field("_entityToBeLaunched").GetValue<ActiveInteractableEntity>();
                bool firing = t.Field("_firing").GetValue<bool>();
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

        [HarmonyPatch]
        public class bhaptics_GasPedalOn
        {
            public static MethodBase TargetMethod()
                => AccessTools.Method("SchellGames.Spectre.Assets.Scripts.Interactables.CarLevel.GasPedal.GasPedal:TurnOn");

            [HarmonyPostfix]
            public static void Postfix() => carMoving = true;
        }

        [HarmonyPatch]
        public class bhaptics_GasPedalOff
        {
            public static MethodBase TargetMethod()
                => AccessTools.Method("SchellGames.Spectre.Assets.Scripts.Interactables.CarLevel.GasPedal.GasPedal:TurnOff");

            [HarmonyPostfix]
            public static void Postfix() => carMoving = false;
        }

        [HarmonyPatch]
        public class bhaptics_CarIgnition
        {
            public static MethodBase TargetMethod()
                => AccessTools.Method("SchellGames.Spectre.Assets.Scripts.Interactables.CarLevel.CarEngine.CarEngine:PerformOnAction");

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
                if (Traverse.Create(__instance).Field("_virusNeutralized").GetValue<bool>())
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
                listener.Response.AddListener(new UnityAction(flash.Flash));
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
