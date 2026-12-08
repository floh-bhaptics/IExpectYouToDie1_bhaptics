using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Resources;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bhaptics.SDK2;
using MelonLoader;

namespace MyBhapticsTactsuit
{
    public class TactsuitVR
    {
        public bool suitDisabled = true;
        private static ManualResetEvent HeartBeat_mrse = new ManualResetEvent(false);

        // Logging of every played event (can be switched off via MelonPreferences in the mod)
        public static bool LogEvents = true;
        // Event keys registered in the bHaptics portal project, with their length in ms (null until loaded)
        private static Dictionary<string, int> knownEvents = null;
        // When each event we started will be finished. BhapticsSDK2.IsPlaying() can't be trusted with this
        // SDK version (the native bool isn't marshalled correctly and comes back true almost always).
        private static readonly Dictionary<string, DateTime> playingUntil = new Dictionary<string, DateTime>();
        private const int DefaultDurationMillis = 1000;
        private static readonly HashSet<string> reportedMissing = new HashSet<string>();


        public void HeartBeatFunc()
        {
            while (true)
            {
                HeartBeat_mrse.WaitOne();
                int id = BhapticsSDK2.Play("heartbeat");
                if (id < 0) LOG("[ERROR] heartbeat loop: Play returned " + id);
                Thread.Sleep(1000);
            }
        }

        public TactsuitVR()
        {
            LOG("Initializing suit");

            var res = BhapticsSDK2.Initialize("6b17a4d44af651180d19473b", "Zqv3H8qQ3tzR8Lg9A0qx");

            suitDisabled = res != 0;
            LOG("Starting HeartBeat and NeckTingle thread... " + res);
            if (suitDisabled) LOG("[ERROR] bHaptics initialization failed (" + res + "), events will not play.");
            new Thread(LoadEventList) { IsBackground = true }.Start();
            Thread HeartBeatThread = new Thread(HeartBeatFunc);
            HeartBeatThread.Start();
        }

        public void LOG(string logStr)
        {
            MelonLogger.Msg(logStr);
        }

        private void LoadEventList()
        {
            try
            {
                var list = BhapticsSDK2.GetEventList();
                var keys = new Dictionary<string, int>();
                if (list != null) foreach (var e in list) if (e != null && e.key != null) keys[e.key.ToLower()] = e.durationMillis;
                knownEvents = keys;
                LOG($"Loaded {keys.Count} events from the bHaptics project.");
            }
            catch (Exception e)
            {
                LOG("[WARNING] Could not load the event list from bHaptics: " + e.Message);
            }
        }

        // All playback goes through here, so every event gets logged with its result.
        private int PlayEvent(string key, float intensity, float duration, float angle, float shift)
        {
            key = key.ToLower();
            string info = $"'{key}' (intensity {intensity:0.##}, duration {duration:0.##}"
                + (angle != 0f || shift != 0f ? $", angle {angle:0}, shift {shift:0.##})" : ")");

            if (knownEvents != null && !knownEvents.ContainsKey(key))
            {
                lock (reportedMissing)
                {
                    if (reportedMissing.Add(key)) LOG($"[ERROR] Event '{key}' does not exist in the bHaptics project!");
                }
            }

            int id;
            try
            {
                id = BhapticsSDK2.Play(key, intensity, duration, angle, shift);
            }
            catch (Exception e)
            {
                LOG($"[ERROR] Playing {info} threw: {e.Message}");
                return -1;
            }

            if (id >= 0)
            {
                int millis = DurationMillis(key);
                lock (playingUntil) playingUntil[key] = DateTime.UtcNow.AddMilliseconds(millis * Math.Max(duration, 0.01f));
            }

            if (id < 0) LOG($"[ERROR] Playing {info} failed, Play returned {id}" + (suitDisabled ? " (SDK not initialized)" : ""));
            else if (LogEvents) LOG($"Play {info} -> request {id}");
            return id;
        }


        public void PlaybackHaptics(String key, float intensity = 1.0f, float duration = 1.0f)
        {
            PlayEvent(key, intensity, duration, 0f, 0f);
        }

        public void PlayBackHit(String key, float xzAngle, float yShift)
        {
            // two parameters can be given to the pattern to move it on the vest:
            // 1. An angle in degrees [0, 360] to turn the pattern to the left
            // 2. A shift [-0.5, 0.5] in y-direction (up and down) to move it up or down
            PlayEvent(key, 1f, 1f, xzAngle, yShift);
        }

        public void GunRecoil(bool isRightHand, float intensity = 1.0f, bool twoHanded = false, bool isShotgun = false, bool isRifle = false)
        {
            float duration = 1.0f;
            string pattern = "recoil_";
            if (isShotgun) pattern += "shotgun";
            else if (isRifle) pattern += "rifle";
            else pattern += "pistol";
            if (twoHanded) pattern += "_twohanded";
            if (isRightHand) pattern += "_r";
            else pattern += "_l";

            PlayEvent(pattern, intensity, duration, 0f, 0f);

        }

        public void ShootBow(bool isRightHand, float intensity = 1.0f)
        {
            float duration = 1.0f;
            string postfix = "_L";
            if (isRightHand) { postfix = "_R"; }

            string keyVest = "ShootBow" + postfix;

            PlayEvent(keyVest, intensity, duration, 0f, 0f);
        }


        public void HeadShot(float hitAngle)
        {
            if (BhapticsSDK2.IsDeviceConnected(PositionType.Head))
            {
                if ((hitAngle < 45f) | (hitAngle > 315f)) { PlaybackHaptics("Headshot_F"); }
                if ((hitAngle > 45f) && (hitAngle < 135f)) { PlaybackHaptics("Headshot_L"); }
                if ((hitAngle > 135f) && (hitAngle < 225f)) { PlaybackHaptics("Headshot_B"); }
                if ((hitAngle > 225f) && (hitAngle < 315f)) { PlaybackHaptics("Headshot_R"); }
            }
            else { PlayBackHit("BulletHit", hitAngle, 0.5f); }
        }

        public void PlayHolsterIn(bool isRight, bool isBack)
        {
            string key = "holster";
            if (isBack) key += "_shoulder";
            else key += "_hip";
            if (isRight) key += "_r";
            else key += "_l";
            PlaybackHaptics(key);
        }

        public void PlayHolsterOut(bool isRight, bool isBack)
        {
            string key = "unholster";
            if (isBack) key += "_shoulder";
            else key += "_hip";
            if (isRight) key += "_r";
            else key += "_l";
            PlaybackHaptics(key);
        }

        public void StartHeartBeat()
        {
            if (LogEvents && !HeartBeat_mrse.WaitOne(0)) LOG("Heartbeat loop started");
            HeartBeat_mrse.Set();
        }

        public void StopHeartBeat()
        {
            if (LogEvents && HeartBeat_mrse.WaitOne(0)) LOG("Heartbeat loop stopped");
            HeartBeat_mrse.Reset();
        }

        public bool HasEvent(string key)
        {
            // as long as the list isn't loaded, assume the event exists
            return knownEvents == null || knownEvents.ContainsKey(key.ToLower());
        }

        public int DurationMillis(string key)
        {
            if (knownEvents != null && knownEvents.TryGetValue(key.ToLower(), out int millis) && millis > 0) return millis;
            return DefaultDurationMillis;
        }

        // Tracked by the mod itself, see playingUntil.
        // earlyMillis > 0 reports "not playing" slightly before the end, for gapless looping.
        public bool IsPlaying(String effect, int earlyMillis = 0)
        {
            lock (playingUntil)
            {
                return playingUntil.TryGetValue(effect.ToLower(), out DateTime until)
                    && DateTime.UtcNow.AddMilliseconds(earlyMillis) < until;
            }
        }

        public void StopHapticFeedback(String effect)
        {
            lock (playingUntil) playingUntil.Remove(effect.ToLower());
            BhapticsSDK2.Stop(effect.ToLower());
        }

        public void StopAllHapticFeedback()
        {
            lock (playingUntil) playingUntil.Clear();
            StopThreads();
            BhapticsSDK2.StopAll();
        }

        public void StopThreads()
        {
            StopHeartBeat();
        }


    }
}
