using System.Collections.Generic;
using DWMPHorde.Config;
using DWMPHorde.Networking;
using UnityEngine;

namespace DWMPHorde.Audio
{
    /// <summary>
    /// Host: creatures hear players talk. Twice a second, each player who spoke (above speech
    /// presence threshold) makes a sound where they stand through vanilla's
    /// <c>Character.alertInArea</c>. The alert radius comes from the player's explicit projection
    /// level (Whisper = unheard, Normal = 170, Shout = 520) rather than microphone hardware gain.
    /// Live walkie-talkies receiving a transmission also emit a small sound where their carrier
    /// stands (<c>WalkieAlertsEnemies</c>).
    /// </summary>
    internal static class VoiceHearing
    {
        private const float WindowSec = 0.5f;
        /// <summary>A walkie playing a transmission alerts creatures around the receiver.</summary>
        private const float RadioSilence = 0.08f;
        private const float RadioRange = 160f;
        private const float RadioPocketRange = 100f;

        private static readonly Dictionary<int, float> _peakRange = new Dictionary<int, float>(); // reset-in: Reset
        /// <summary>Who talked on the radio this half second (their own radio does not play it).</summary>
        private static readonly HashSet<int> _radioTalkers = new HashSet<int>(); // reset-in: Reset
        private static readonly List<int> _ids = new List<int>(); // process-scoped: scratch
        private static float _nextWindow; // reset-in: Reset

        internal static void Reset()
        {
            _peakRange.Clear();
            _radioTalkers.Clear();
            _nextWindow = 0f;
        }

        internal static void Forget(int playerId)
        {
            _peakRange.Remove(playerId);
            _radioTalkers.Remove(playerId);
        }

        /// <summary>
        /// Records one packet of <paramref name="playerId"/>'s voice in <paramref name="projection"/>
        /// with speech activity <paramref name="activity"/> (0..1).
        /// </summary>
        internal static void Heard(int playerId, VoiceProjection projection, float activity, bool walkie)
        {
            var net = ModRuntime.Network;
            if (net == null || net.Role != NetworkRole.Host || playerId <= 0 || !Enabled)
                return;
            if (walkie && activity >= RadioSilence && WalkieEnabled)
                _radioTalkers.Add(playerId);

            float range = VoiceCodec.EnemyAlertRangeFor(projection, activity);
            if (range <= 0f)
                return;
            if (!_peakRange.TryGetValue(playerId, out float peak) || range > peak)
                _peakRange[playerId] = range;
        }

        private static bool Enabled => ModConfig.VoiceAlertsEnemies == null || ModConfig.VoiceAlertsEnemies.Value;

        private static bool WalkieEnabled => ModConfig.WalkieAlertsEnemies == null || ModConfig.WalkieAlertsEnemies.Value;

        internal static void Tick(LanNetworkManager net)
        {
            if (net == null || net.Role != NetworkRole.Host)
            {
                _peakRange.Clear();
                _radioTalkers.Clear();
                return;
            }
            if (Time.unscaledTime < _nextWindow)
                return;
            _nextWindow = Time.unscaledTime + WindowSec;
            if (_peakRange.Count == 0 && _radioTalkers.Count == 0)
                return;
            if (!Enabled || Core.loadingGame || Core.mainMenu)
            {
                _peakRange.Clear();
                _radioTalkers.Clear();
                return;
            }
            if (_radioTalkers.Count > 0)
            {
                if (WalkieEnabled)
                    AlertRadios(net);
                else
                    _radioTalkers.Clear();
            }

            _ids.Clear();
            _ids.AddRange(_peakRange.Keys);
            foreach (int id in _ids)
            {
                float range = _peakRange[id];
                if (range > 0f && TryPosition(net, id, out Vector3 pos))
                    Character.alertInArea(pos, range, dangerousSound: false, 1f);
            }
            _peakRange.Clear();
        }

        private static void AlertRadios(LanNetworkManager net)
        {
            if (_radioTalkers.Count == 0)
                return;

            AlertRadio(net, net.LocalPlayerId, VoiceChatService.LocalWalkieState);
            foreach (KeyValuePair<int, RemotePlayerState> kv in net.RemotePlayers)
            {
                if (kv.Value != null)
                    AlertRadio(net, kv.Key, kv.Value.WalkieState);
            }
            _radioTalkers.Clear();
        }

        private static void AlertRadio(LanNetworkManager net, int id, byte state)
        {
            if (!WalkieStates.Live(state) || !TryPosition(net, id, out Vector3 pos))
                return;
            bool linked = false;
            foreach (int t in _radioTalkers)
            {
                if (t == id)
                    continue;
                if (TryPosition(net, t, out _) && VoiceChatService.RadioLinked(t, id))
                {
                    linked = true;
                    break;
                }
            }
            if (!linked)
                return;
            float range = WalkieStates.InHand(state) ? RadioRange : RadioPocketRange;
            Character.alertInArea(pos, range, dangerousSound: false, 1f);
        }

        private static bool TryPosition(LanNetworkManager net, int id, out Vector3 pos)
        {
            pos = Vector3.zero;
            if (id == net.LocalPlayerId)
            {
                Player p = Player.Instance;
                if (p == null || !p.alive || p.dying)
                    return false;
                pos = p._transform != null ? p._transform.position : p.transform.position;
                return true;
            }
            var proxy = net.GetProxy(id);
            if (proxy == null || !proxy.isActiveAndEnabled)
                return false;
            CharBase cb = proxy.CachedCharBase;
            if (cb != null && !cb.alive)
                return false;
            pos = proxy.transform.position;
            return true;
        }
    }
}
