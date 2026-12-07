using DWMPHorde.Audio;
using DWMPHorde.Config;
using UnityEngine;

namespace DWMPHorde
{
    /// <summary>
    /// Subtle, icon-free center-bottom HUD text for voice feedback: appears snappily when cycling
    /// Whisper / Normal / Shout (or toggling mic mute), holds briefly, and fades out smoothly.
    /// Also shows a minimal muted text line when receiving on your own walkie-talkie.
    /// No sound cues, no icons.
    /// </summary>
    public sealed class VoiceHud : MonoBehaviour
    {
        private const float FadeInSec = 0.08f;
        private const float HoldSec = 1.45f;
        private const float FadeOutSec = 0.55f;
        private const float RadioFadeSec = 0.45f;

        /// <summary>1080p UI pixels above the bottom edge (centered cleanly above the hotbar).</summary>
        private const float BottomZ = 128f;
        private const float RadioOffsetZ = 24f;

        private static readonly Color WhisperColor = new Color(0.62f, 0.66f, 0.70f, 1f);
        private static readonly Color NormalColor = new Color(0.84f, 0.84f, 0.82f, 1f);
        private static readonly Color ShoutColor = new Color(0.96f, 0.94f, 0.90f, 1f);
        private static readonly Color MutedColor = new Color(0.76f, 0.60f, 0.60f, 1f);
        private static readonly Color RadioColor = new Color(0.66f, 0.68f, 0.66f, 1f);

        private static VoiceHud _instance; // process-scoped: single HUD component
        private tk2dTextMesh _statusLabel;
        private tk2dTextMesh _radioLabel;

        private string _statusEnglish;
        private Color _statusColor = NormalColor;
        private float _statusShownAt = -100f;

        private string _radioCaller;
        private float _radioAlpha;

        public static void EnsureExists()
        {
            if (_instance != null)
                return;
            var go = new GameObject("YokWare_VoiceHud");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<VoiceHud>();
        }

        public static void Reset()
        {
            if (_instance == null)
                return;
            _instance._statusEnglish = null;
            _instance._statusShownAt = -100f;
            _instance._radioCaller = null;
            _instance._radioAlpha = 0f;
            Hide(_instance._statusLabel);
            Hide(_instance._radioLabel);
        }

        internal static void ShowProjection(VoiceProjection mode)
        {
            EnsureExists();
            if (_instance == null)
                return;
            _instance._statusEnglish = VoiceCodec.ProjectionLabel(mode);
            _instance._statusColor = mode == VoiceProjection.Whisper
                ? WhisperColor
                : mode == VoiceProjection.Shout ? ShoutColor : NormalColor;
            _instance._statusShownAt = Time.unscaledTime;
        }

        internal static void ShowMute(bool muted)
        {
            EnsureExists();
            if (_instance == null)
                return;
            _instance._statusEnglish = muted ? "Mic muted" : "Mic unmuted";
            _instance._statusColor = muted ? MutedColor : NormalColor;
            _instance._statusShownAt = Time.unscaledTime;
        }

        private static bool Enabled
        {
            get
            {
                string mode = ModConfig.VoiceHudMode?.Value ?? "auto";
                return !string.Equals(mode, "off", System.StringComparison.OrdinalIgnoreCase);
            }
        }

        private void LateUpdate()
        {
            if (!Enabled || Core.mainMenu || Core.loadingGame || HudText.Source == null)
            {
                _radioAlpha = 0f;
                _radioCaller = null;
                Hide(_statusLabel);
                Hide(_radioLabel);
                return;
            }

            Player p = Player.Instance;
            if (p == null || !p.alive)
            {
                _radioAlpha = 0f;
                _radioCaller = null;
                Hide(_statusLabel);
                Hide(_radioLabel);
                return;
            }
            if (p.inMenu() || p.inDialogue)
            {
                if (string.IsNullOrEmpty(VoiceChatService.ActiveRadioCallerName) && _radioAlpha > 0f)
                {
                    _radioAlpha = Mathf.MoveTowards(_radioAlpha, 0f, Time.unscaledDeltaTime / RadioFadeSec);
                    if (_radioAlpha <= 0f)
                        _radioCaller = null;
                }
                Hide(_statusLabel);
                Hide(_radioLabel);
                return;
            }

            float cx = Mathf.Round(Screen.width * 0.5f);
            float scale = HudText.Scale;

            // 1. Snappy center-bottom projection / mute fade text.
            float statusAlpha = ComputeStatusAlpha();
            if (statusAlpha > 0f && !string.IsNullOrEmpty(_statusEnglish))
            {
                if (_statusLabel == null)
                    _statusLabel = CreateCentered("YokWare_VoiceModeText");
                if (_statusLabel != null)
                {
                    HudText.FollowScale(_statusLabel);
                    float eased = Mathf.SmoothStep(0f, 1f, statusAlpha);
                    HudText.Set(_statusLabel, Loc.T(_statusEnglish),
                        new Color(_statusColor.r, _statusColor.g, _statusColor.b, eased * 0.92f));
                    HudText.Place(_statusLabel, cx, Mathf.Round(BottomZ * scale));
                    if (!_statusLabel.gameObject.activeSelf)
                        _statusLabel.gameObject.SetActive(true);
                }
            }
            else
            {
                Hide(_statusLabel);
            }

            // 2. Subtle muted text when receiving a walkie transmission.
            string caller = VoiceChatService.ActiveRadioCallerName;
            if (!string.IsNullOrEmpty(caller))
            {
                _radioCaller = caller;
                _radioAlpha = Mathf.MoveTowards(_radioAlpha, 1f, Time.unscaledDeltaTime / 0.10f);
            }
            else if (_radioAlpha > 0f)
            {
                _radioAlpha = Mathf.MoveTowards(_radioAlpha, 0f, Time.unscaledDeltaTime / RadioFadeSec);
                if (_radioAlpha <= 0f)
                    _radioCaller = null;
            }

            if (_radioAlpha > 0f && !string.IsNullOrEmpty(_radioCaller))
            {
                if (_radioLabel == null)
                    _radioLabel = CreateCentered("YokWare_VoiceRadioText");
                if (_radioLabel != null)
                {
                    HudText.FollowScale(_radioLabel);
                    float eased = Mathf.SmoothStep(0f, 1f, _radioAlpha);
                    string line = Loc.T("Radio") + ": " + _radioCaller;
                    HudText.Set(_radioLabel, line,
                        new Color(RadioColor.r, RadioColor.g, RadioColor.b, eased * 0.78f));
                    float radioZ = statusAlpha > 0f ? (BottomZ + RadioOffsetZ) : BottomZ;
                    HudText.Place(_radioLabel, cx, Mathf.Round(radioZ * scale));
                    if (!_radioLabel.gameObject.activeSelf)
                        _radioLabel.gameObject.SetActive(true);
                }
            }
            else
            {
                Hide(_radioLabel);
            }
        }

        private float ComputeStatusAlpha()
        {
            if (string.IsNullOrEmpty(_statusEnglish))
                return 0f;
            float t = Time.unscaledTime - _statusShownAt;
            if (t < 0f)
                return 0f;
            if (t < FadeInSec)
                return t / FadeInSec;
            if (t < FadeInSec + HoldSec)
                return 1f;
            float outT = t - FadeInSec - HoldSec;
            if (outT >= FadeOutSec)
                return 0f;
            return 1f - outT / FadeOutSec;
        }

        private static tk2dTextMesh CreateCentered(string name)
        {
            tk2dTextMesh tm = HudText.Create(name);
            if (tm == null)
                return null;
            tm.anchor = TextAnchor.LowerCenter;
            tm.Commit();
            return tm;
        }

        private static void Hide(tk2dTextMesh tm)
        {
            if (tm != null && tm.gameObject.activeSelf)
                tm.gameObject.SetActive(false);
        }
    }
}
