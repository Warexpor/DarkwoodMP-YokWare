using DWMPHorde.Players;
using DWMPHorde.Sync;
using UnityEngine;

namespace DWMPHorde.Spectator
{
    public sealed partial class SpectatorModeController
    {
        /// <summary>Seconds: the F4 line fades in, stays, fades away.</summary>
        private const float PromptFadeIn = 0.6f, PromptHold = 5f, PromptFadeOut = 1.2f;
        /// <summary>1080p pixels above the bottom edge.</summary>
        private const float PromptZ = 96f;
        private const float WatchingZ = 66f;
        private static readonly Color PromptColor = new Color(0.62f, 0.62f, 0.62f, 1f);
        private static readonly Color WatchingColor = new Color(0.88f, 0.86f, 0.80f, 0.92f);

        private tk2dTextMesh _prompt;
        private tk2dTextMesh _watching;
        private bool _promptWasSpectating;
        private float _promptSince = -100f;
        private string _promptText;
        private string _watchingText;

        /// <summary>
        /// Persistent "Watching: Name (2/3)" line plus a short-lived F4/Shift+F4 hint when spectating begins.
        /// </summary>
        private void LateUpdate()
        {
            bool spectating = IsSpectating;
            if (spectating && !_promptWasSpectating)
            {
                _promptText = PromptLine();
                _promptSince = Time.unscaledTime;
            }
            _promptWasSpectating = spectating;

            bool uiVisible = spectating && !Core.mainMenu && !Core.loadingGame && HudText.Source != null;
            UpdateWatchingLabel(uiVisible);

            float t = Time.unscaledTime - _promptSince;
            float alpha = !uiVisible || _promptText == null ? 0f
                : t < PromptFadeIn ? t / PromptFadeIn
                : t < PromptFadeIn + PromptHold ? 1f
                : 1f - (t - PromptFadeIn - PromptHold) / PromptFadeOut;
            if (alpha <= 0f)
            {
                if (_prompt != null && _prompt.gameObject.activeSelf)
                    _prompt.gameObject.SetActive(false);
                return;
            }
            if (_prompt == null)
            {
                _prompt = HudText.Create("YokWare_SpectatePrompt");
                if (_prompt == null)
                    return;
                _prompt.anchor = TextAnchor.LowerCenter;
                _prompt.Commit();
            }
            HudText.FollowScale(_prompt);
            HudText.Set(_prompt, _promptText,
                new Color(PromptColor.r, PromptColor.g, PromptColor.b, Mathf.SmoothStep(0f, 1f, alpha) * 0.9f));
            HudText.Place(_prompt, Mathf.Round(Screen.width * 0.5f), Mathf.Round(PromptZ * HudText.Scale));
            if (!_prompt.gameObject.activeSelf)
                _prompt.gameObject.SetActive(true);
        }

        private void UpdateWatchingLabel(bool visible)
        {
            if (!visible || _followTarget == null)
            {
                if (_watching != null && _watching.gameObject.activeSelf)
                    _watching.gameObject.SetActive(false);
                return;
            }
            string line = BuildWatchingLine();
            if (string.IsNullOrEmpty(line))
            {
                if (_watching != null && _watching.gameObject.activeSelf)
                    _watching.gameObject.SetActive(false);
                return;
            }
            if (_watching == null)
            {
                _watching = HudText.Create("YokWare_SpectateWatching");
                if (_watching == null)
                    return;
                _watching.anchor = TextAnchor.LowerCenter;
                _watching.Commit();
            }
            HudText.FollowScale(_watching);
            if (!string.Equals(line, _watchingText, System.StringComparison.Ordinal))
                _watchingText = line;
            HudText.Set(_watching, _watchingText, WatchingColor);
            HudText.Place(_watching, Mathf.Round(Screen.width * 0.5f), Mathf.Round(WatchingZ * HudText.Scale));
            if (!_watching.gameObject.activeSelf)
                _watching.gameObject.SetActive(true);
        }

        private string BuildWatchingLine()
        {
            var proxy = _followTarget != null ? _followTarget.GetComponent<RemotePlayerProxy>() : null;
            if (proxy == null)
                return null;
            string name = PlayerNames.Shown(proxy.PlayerId);
            int index = 0;
            int total = 0;
            var net = ModRuntime.Network;
            if (net != null)
            {
                int targetId = proxy.PlayerId;
                int before = 0;
                foreach (var p in net.GetAllProxies())
                {
                    if (!IsPresent(p))
                        continue;
                    total++;
                    if (p.PlayerId < targetId)
                        before++;
                }
                index = before + 1;
            }
            string prefix = Loc.T("Watching:");
            return total > 1
                ? prefix + " " + name + " (" + index + "/" + total + ")"
                : prefix + " " + name;
        }

        private static string PromptLine()
        {
            // Held in spectator (dead at night or in a dream): F4 only cycles, it never returns to the body.
            bool held = DeathStateTracker.LocalNightDeath || FinalDreamsceneManager.IsLocalDead;
            if (!held)
                return Loc.T("F4 / Shift+F4 - next / prev player, then back to yourself");
            var net = ModRuntime.Network;
            int others = 0;
            if (net != null)
                foreach (var p in net.GetAllProxies())
                    if (p != null) others++;
            return others > 1 ? Loc.T("F4 / Shift+F4 - next / prev player") : null;
        }
    }
}
