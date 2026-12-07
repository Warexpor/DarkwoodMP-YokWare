using System;
using System.Collections.Generic;
using DWMPHorde.Config;
using DWMPHorde.Logging;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using LiteNetLib;
using UnityEngine;
using YokWare.VanillaMenu;

namespace DWMPHorde
{
    /// <summary>
    /// Co-op text chat, drawn like the game's own text: the outlined hover-label font in the lower
    /// left corner, no box. Ctrl+C opens the line ("Say:"), Enter sends, Esc closes, Ctrl+V pastes.
    /// A line shows at once and fades out smoothly after a while; all come back while typing. What
    /// is said stays in the chat (nothing is shown over the players). While typing
    /// <see cref="UiInputLock"/> holds vanilla gameplay input (movement, hotbar keys, walkie TX).
    /// </summary>
    public sealed class ChatHud : MonoBehaviour
    {
        /// <summary>Config <c>[Network] ChatEnabled</c> (default on).</summary>
        public static bool Enabled => ModConfig.ChatEnabled != null && ModConfig.ChatEnabled.Value;

        private const string LockOwner = "chat";
        private const float AntiSpamSec = 0.25f;
        private const int MaxMessage = 160;
        private const int CounterShowThreshold = 130;
        private const int MaxAllowedVisibleLines = 16;
        private const int MaxHistory = 40;
        private const int MaxSentHistory = 24;

        private static float LineVisibleSec => Mathf.Clamp(ModConfig.ChatLineLifetime?.Value ?? 14f, 3f, 30f);
        private static float FadeSec => Mathf.Clamp(ModConfig.ChatFadeSeconds?.Value ?? 2.5f, 0.2f, 5f);
        private static int MaxVisibleLines => Mathf.Clamp(ModConfig.ChatMaxLines?.Value ?? 8, 4, MaxAllowedVisibleLines);
        private static float TextScaleMult => Mathf.Clamp(ModConfig.ChatTextScale?.Value ?? 1f, 0.75f, 1.5f);
        private static float OpacityMult => Mathf.Clamp(ModConfig.ChatOpacity?.Value ?? 1f, 0.3f, 1f);

        // Layout in 1080p HUD pixels (scaled like the vanilla HUD).
        private const float Left = 40f;
        private const float InputBottom = 150f;
        private const float LineGap = 4f;
        private const float Width = 620f;

        private static readonly Color NameColor = new Color(0.62f, 0.62f, 0.62f, 1f);
        private static readonly Color TextColor = new Color(0.92f, 0.92f, 0.92f, 1f);
        private static readonly Color SystemColor = new Color(0.55f, 0.55f, 0.55f, 1f);

        private sealed class Line
        {
            public string Name;
            public string Text;
            public float At;
            /// <summary>"Name: " as measured for the name column, made once.</summary>
            public string LabelPadded;
            public string Label;
            public HudText.SizeCache LabelSize;
            /// <summary>Shown alpha: up at once, down smoothly (<see cref="LineAlpha"/>).</summary>
            public float Alpha;
        }

        private sealed class Row
        {
            public tk2dTextMesh Name;
            public tk2dTextMesh Text;
            public Renderer TextRenderer;
            public HudText.SizeCache LineHeight;
        }

        private static ChatHud _instance; // process-scoped: one HUD component
        private readonly List<Line> _lines = new List<Line>(MaxHistory);
        private readonly List<string> _sentHistory = new List<string>(MaxSentHistory);
        private readonly Row[] _rows = new Row[MaxAllowedVisibleLines];
        private readonly TextEditBuffer _editor = new TextEditBuffer();
        private tk2dTextMesh _sayLabel;
        private tk2dTextMesh _sayText;
        private bool _inputOpen;
        private int _openedFrame = -1;
        private int _scrollOffset;
        private int _historyIndex = -1;
        private string _savedDraft = "";
        private float _lastLocalSend;
        private Renderer _sayRenderer;
        private HudText.SizeCache _sayLineHeight;
        private HudText.SizeCache _sayWidth;
        private string _say; // current Say prompt text the padded copy was made from
        private string _sayPadded;
        private string _draftShownFrom;
        private int _draftShownCaretPos = -1;
        private bool _draftShownCaret;
        private bool _draftShownSelectAll;
        private string _draftShown;
        private static string _cachedKeySpec; // process-scoped: parsed ChatKey cache
        private static KeyCode _cachedKeyCode = KeyCode.C; // process-scoped: parsed ChatKey cache
        private static bool _cachedKeyCtrl = true; // process-scoped: parsed ChatKey cache

        public static bool IsInputOpen => Enabled && _instance != null && _instance._inputOpen;

        /// <summary>
        /// Session end: drop history, close the input and release the input lock so a
        /// half-typed draft or old lines never leak into the next session.
        /// </summary>
        public static void Reset()
        {
            if (_instance != null)
            {
                _instance._lines.Clear();
                _instance._sentHistory.Clear();
                _instance._inputOpen = false;
                _instance._scrollOffset = 0;
                _instance._historyIndex = -1;
                _instance._savedDraft = "";
                _instance._editor.Clear();
            }
            UiInputLock.Set(LockOwner, false);
        }

        public static void EnsureExists()
        {
            if (_instance != null) return;
            var go = new GameObject("YokWare_ChatHud");
            UnityEngine.Object.DontDestroyOnLoad(go);
            _instance = go.AddComponent<ChatHud>();
        }

        public static void OnRemote(ChatMessagePayload msg)
        {
            if (!Enabled) return;
            EnsureExists();
            if (_instance == null) return;
            string name = PlayerNames.Shown(msg.SenderId);
            _instance.AddLine(name, msg.Message);
        }

        /// <summary>A line from the mod itself (map pings), shown with the chat history.</summary>
        public static void AddSystemLine(string line)
        {
            if (!Enabled || string.IsNullOrEmpty(line)) return;
            EnsureExists();
            if (_instance == null) return;
            _instance.AddLine(null, line);
        }

        private static bool InWorld => !Core.mainMenu && !Core.loadingGame && Player.Instance != null;

        private static bool ChatOpenKeyPressed()
        {
            string spec = (ModConfig.ChatKey?.Value ?? "Ctrl+C").Trim();
            if (!string.Equals(spec, _cachedKeySpec, StringComparison.Ordinal))
            {
                _cachedKeySpec = spec;
                if (string.IsNullOrEmpty(spec) || string.Equals(spec, "None", StringComparison.OrdinalIgnoreCase))
                {
                    _cachedKeyCode = KeyCode.None;
                    _cachedKeyCtrl = false;
                }
                else if (spec.StartsWith("Ctrl+", StringComparison.OrdinalIgnoreCase))
                {
                    _cachedKeyCtrl = true;
                    if (!Enum.TryParse(spec.Substring(5).Trim(), true, out _cachedKeyCode))
                        _cachedKeyCode = KeyCode.C;
                }
                else
                {
                    _cachedKeyCtrl = false;
                    if (!Enum.TryParse(spec, true, out _cachedKeyCode))
                    {
                        _cachedKeyCtrl = true;
                        _cachedKeyCode = KeyCode.C;
                    }
                }
            }
            if (_cachedKeyCode == KeyCode.None)
                return false;
            if (_cachedKeyCtrl && !(Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)))
                return false;
            return Input.GetKeyDown(_cachedKeyCode);
        }

        private void Update()
        {
            if (!Enabled)
            {
                if (_inputOpen)
                    ToggleInput(false);
                return;
            }

            bool spectating = Spectator.SpectatorModeController.Instance != null
                && Spectator.SpectatorModeController.Instance.IsSpectating;

            // Scene change / title / pause menu: nothing to type into. A non-spectating death too:
            // vanilla closes every screen on it, and chat must not hold the input gate through respawn.
            // Night/dream-dead spectators keep text chat usable while watching teammates.
            if (_inputOpen && (!InWorld || (!spectating && (Player.Instance.health <= 0f || DeathStateTracker.LocalDown))))
                ToggleInput(false);

            bool canOpen = UiInputLock.CanOpenOverlay || (spectating && !Core.mainMenu && !Core.loadingGame);
            if (!_inputOpen && InWorld && canOpen && ChatOpenKeyPressed())
            {
                ToggleInput(true);
            }

            // Hold the vanilla input gate every frame while typing (dialogue/cutscene code
            // clears Core.forbidInputs on its own schedule).
            UiInputLock.Set(LockOwner, _inputOpen);

            if (!_inputOpen || Time.frameCount == _openedFrame)
                return;

            // Scrollback with mouse wheel or PageUp/PageDown while typing.
            int maxScroll = Mathf.Max(0, _lines.Count - MaxVisibleLines);
            float wheel = Input.mouseScrollDelta.y;
            if (wheel > 0.01f)
                _scrollOffset = Mathf.Min(maxScroll, _scrollOffset + 2);
            else if (wheel < -0.01f)
                _scrollOffset = Mathf.Max(0, _scrollOffset - 2);
            if (Input.GetKeyDown(KeyCode.PageUp))
                _scrollOffset = Mathf.Min(maxScroll, _scrollOffset + Mathf.Max(1, MaxVisibleLines - 1));
            else if (Input.GetKeyDown(KeyCode.PageDown))
                _scrollOffset = Mathf.Max(0, _scrollOffset - Mathf.Max(1, MaxVisibleLines - 1));
            if (_scrollOffset > maxScroll)
                _scrollOffset = maxScroll;

            // Sent-message history on Up/Down.
            if (Input.GetKeyDown(KeyCode.UpArrow))
            {
                StepSentHistory(-1);
                return;
            }
            if (Input.GetKeyDown(KeyCode.DownArrow))
            {
                StepSentHistory(1);
                return;
            }

            TextEditInput.Result r = TextEditInput.Poll(_editor, MaxMessage, replaceNewlinesWithSpace: true);
            if (r.Cancelled)
            {
                ToggleInput(false);
                return;
            }
            if (r.Submitted)
            {
                TrySend();
                return;
            }
            if (r.Changed)
                _historyIndex = -1;
        }

        private void StepSentHistory(int delta)
        {
            if (_sentHistory.Count == 0)
                return;
            if (_historyIndex < 0)
            {
                if (delta > 0)
                    return;
                _savedDraft = _editor.Text;
                _historyIndex = _sentHistory.Count - 1;
                _editor.Reset(_sentHistory[_historyIndex]);
                return;
            }
            int next = _historyIndex + delta;
            if (next < 0)
                next = 0;
            if (next >= _sentHistory.Count)
            {
                _historyIndex = -1;
                _editor.Reset(_savedDraft);
                return;
            }
            _historyIndex = next;
            _editor.Reset(_sentHistory[_historyIndex]);
        }

        private void ToggleInput(bool open)
        {
            _inputOpen = open;
            _scrollOffset = 0;
            _historyIndex = -1;
            _savedDraft = "";
            _editor.Clear();
            if (open)
                _openedFrame = Time.frameCount;
            UiInputLock.Set(LockOwner, open);
        }

        // ------------------------------------------------------------------
        // Drawing
        // ------------------------------------------------------------------

        private void LateUpdate()
        {
            bool show = Enabled && InWorld && Singleton<UI>.Instance != null && Singleton<UI>.Instance.gameObject.activeInHierarchy;
            float s = HudText.Scale;
            float x = Left * s;
            float z = InputBottom * s;
            float now = Time.unscaledTime;
            GameObject src = HudText.Source; // read once a frame for every follow and place

            // The "Say:" line.
            float scaleMult = TextScaleMult;
            float opacity = OpacityMult;
            int visibleCap = MaxVisibleLines;
            bool typing = show && _inputOpen;
            if (typing && EnsureInput())
            {
                bool caret = ((int)(now * 2f) & 1) == 0;
                ApplyTextScale(_sayLabel, src, scaleMult);
                ApplyTextScale(_sayText, src, scaleMult);
                string say = BuildSayPrompt();
                if (!string.Equals(say, _say, StringComparison.Ordinal))
                {
                    _say = say;
                    _sayPadded = say + " ";
                }
                HudText.Set(_sayLabel, say, Fade(NameColor, opacity));
                HudText.Place(_sayLabel, src, x, z);
                float textX = x + _sayWidth.Get(_sayLabel, _sayPadded).x;
                Wrap(_sayText, Width * s - (textX - x));
                string draft = _editor.Text;
                if (_draftShown == null || !ReferenceEquals(draft, _draftShownFrom) || caret != _draftShownCaret
                    || _editor.Caret != _draftShownCaretPos || _editor.SelectAll != _draftShownSelectAll)
                {
                    _draftShownFrom = draft;
                    _draftShownCaret = caret;
                    _draftShownCaretPos = _editor.Caret;
                    _draftShownSelectAll = _editor.SelectAll;
                    _draftShown = _editor.Render(caret);
                }
                HudText.Set(_sayText, _draftShown, Fade(TextColor, opacity));
                HudText.Place(_sayText, src, textX, z);
                SetActive(_sayLabel, true);
                SetActive(_sayText, true);
                if (_sayRenderer == null)
                    _sayRenderer = _sayText.GetComponent<Renderer>();
                z += Height(_sayText, _sayRenderer, ref _sayLineHeight) + LineGap * 2f * s;
            }
            else
            {
                SetActive(_sayLabel, false);
                SetActive(_sayText, false);
            }

            // History, newest at the bottom (offset by _scrollOffset while typing).
            int maxScroll = Mathf.Max(0, _lines.Count - visibleCap);
            int scroll = typing ? Mathf.Clamp(_scrollOffset, 0, maxScroll) : 0;
            int startIdx = _lines.Count - 1 - scroll;
            int row = 0;
            for (int i = startIdx; show && i >= 0 && row < visibleCap; i--)
            {
                Line line = _lines[i];
                float alpha = LineAlpha(line, typing, now) * opacity;
                if (alpha <= 0f)
                    break;
                Row r = EnsureRow(row);
                if (r == null)
                    break;
                row++;
                ApplyTextScale(r.Name, src, scaleMult);
                ApplyTextScale(r.Text, src, scaleMult);

                float textX = x;
                bool named = !string.IsNullOrEmpty(line.Name);
                if (named)
                {
                    if (line.Label == null)
                    {
                        line.Label = line.Name + ":";
                        line.LabelPadded = line.Label + " ";
                    }
                    HudText.Set(r.Name, line.Label, Fade(NameColor, alpha));
                    textX = x + line.LabelSize.Get(r.Name, line.LabelPadded).x;
                }
                SetActive(r.Name, named);
                // Wrapped under its own start, so a long line reads as one block beside the name.
                Wrap(r.Text, Width * s - (textX - x));
                HudText.Set(r.Text, line.Text, Fade(named ? TextColor : SystemColor, alpha));
                SetActive(r.Text, true);
                if (r.TextRenderer == null)
                    r.TextRenderer = r.Text.GetComponent<Renderer>();
                float h = Height(r.Text, r.TextRenderer, ref r.LineHeight);
                float top = z + h;
                if (named)
                    HudText.Place(r.Name, src, x, top);
                HudText.Place(r.Text, src, textX, top);
                z = top + LineGap * s;
            }
            for (int i = row; i < _rows.Length; i++)
            {
                if (_rows[i] == null)
                    continue;
                SetActive(_rows[i].Name, false);
                SetActive(_rows[i].Text, false);
            }
        }

        private string BuildSayPrompt()
        {
            string baseSay = Loc.T("Say:");
            bool showCount = _editor.Length >= CounterShowThreshold;
            bool scrolled = _scrollOffset > 0;
            if (!showCount && !scrolled)
                return baseSay;
            string prefix = baseSay.EndsWith(":", StringComparison.Ordinal)
                ? baseSay.Substring(0, baseSay.Length - 1)
                : baseSay;
            if (showCount && scrolled)
                return prefix + " (" + _editor.Length + "/" + MaxMessage + ", +" + _scrollOffset + "):";
            if (showCount)
                return prefix + " (" + _editor.Length + "/" + MaxMessage + "):";
            return prefix + " (+" + _scrollOffset + "):";
        }

        private static void ApplyTextScale(tk2dTextMesh tm, GameObject src, float mult)
        {
            HudText.FollowScale(tm, src);
            if (tm != null && Mathf.Abs(mult - 1f) > 0.001f)
                tm.transform.localScale *= mult;
        }

        /// <summary>Wrap at <paramref name="widthPx"/> UI pixels (the mesh wraps in its own units).</summary>
        private static void Wrap(tk2dTextMesh tm, float widthPx)
        {
            float local = Mathf.Max(120f * HudText.Scale, widthPx) / Mathf.Max(0.0001f, tm.transform.localScale.x);
            int want = Mathf.RoundToInt(local);
            if (tm.formatting && tm.wordWrapWidth == want)
                return;
            tm.formatting = true;
            tm.wordWrapWidth = want;
            tm.Commit();
        }

        /// <summary>
        /// A line shows at once (new, or the chat opened) and goes smoothly: after its time, or when
        /// the chat closes on lines already past it, it eases out over <see cref="FadeSec"/>.
        /// </summary>
        private static float LineAlpha(Line line, bool typing, float now)
        {
            bool want = typing || now - line.At < LineVisibleSec;
            if (want)
                line.Alpha = 1f;
            else if (line.Alpha > 0f)
                line.Alpha = Mathf.Max(0f, line.Alpha - Time.unscaledDeltaTime / FadeSec);
            // Linear in time, eased on screen: a slow start and a soft end.
            return Mathf.SmoothStep(0f, 1f, line.Alpha);
        }

        private static Color Fade(Color c, float a) => new Color(c.r, c.g, c.b, c.a * a);

        private static void SetActive(tk2dTextMesh tm, bool on)
        {
            if (tm != null && tm.gameObject.activeSelf != on)
                tm.gameObject.SetActive(on);
        }

        /// <summary>Height of a laid-out text in UI pixels (one line at least).</summary>
        private static float Height(tk2dTextMesh tm, Renderer rend, ref HudText.SizeCache oneLine)
        {
            float h = rend != null && rend.enabled && tm.gameObject.activeInHierarchy ? rend.bounds.size.z : 0f;
            float one = oneLine.Get(tm, "Ay").y;
            return Mathf.Max(h, one);
        }

        private bool EnsureInput()
        {
            if (_sayLabel == null)
                _sayLabel = Create("YokWare_ChatSay", TextAnchor.UpperLeft);
            if (_sayText == null)
                _sayText = Create("YokWare_ChatDraft", TextAnchor.UpperLeft);
            if (_sayLabel != null)
                _sayLabel.anchor = TextAnchor.LowerLeft;
            if (_sayText != null)
                _sayText.anchor = TextAnchor.LowerLeft;
            return _sayLabel != null && _sayText != null;
        }

        private Row EnsureRow(int i)
        {
            Row r = _rows[i];
            if (r == null)
                r = _rows[i] = new Row();
            if (r.Name == null)
                r.Name = Create("YokWare_ChatName" + i, TextAnchor.UpperLeft);
            if (r.Text == null)
                r.Text = Create("YokWare_ChatLine" + i, TextAnchor.UpperLeft);
            return r.Name != null && r.Text != null ? r : null;
        }

        private static tk2dTextMesh Create(string name, TextAnchor anchor)
        {
            tk2dTextMesh tm = HudText.Create(name);
            if (tm == null)
                return null;
            tm.anchor = anchor;
            tm.Commit();
            return tm;
        }

        // ------------------------------------------------------------------
        // Sending
        // ------------------------------------------------------------------

        private void TrySend()
        {
            string msg = (_editor.Text ?? "").Trim();
            if (string.IsNullOrEmpty(msg))
            {
                ToggleInput(false);
                return;
            }
            if (Time.unscaledTime - _lastLocalSend < AntiSpamSec)
            {
                AddLine(null, Loc.T("Slow down — wait a moment before sending again."));
                return;
            }
            ToggleInput(false);
            _lastLocalSend = Time.unscaledTime;

            var net = ModRuntime.Network;
            if (net == null || net.Role == NetworkRole.Offline)
            {
                AddLine(null, Loc.T("[System] Not in a session."));
                return;
            }

            if (msg.Length > MaxMessage)
                msg = msg.Substring(0, MaxMessage);

            if (_sentHistory.Count == 0 || !string.Equals(_sentHistory[_sentHistory.Count - 1], msg, StringComparison.Ordinal))
            {
                _sentHistory.Add(msg);
                while (_sentHistory.Count > MaxSentHistory)
                    _sentHistory.RemoveAt(0);
            }

            var payload = new ChatMessagePayload
            {
                SenderId = net.LocalPlayerId,
                SenderName = PlayerNames.LocalName(),
                Message = msg
            };

            AddLine(PlayerNames.Shown(net.LocalPlayerId), payload.Message);

            // Reliable + Forwardable: host fans out to other clients.
            net.Broadcast(NetMessageType.ChatMessage, w => payload.Serialize(w), DeliveryMethod.ReliableOrdered);
            ModLog.Event(LogCat.UI, "[CHAT] " + payload.SenderName + ": " + payload.Message);
        }

        private void AddLine(string name, string text)
        {
            _lines.Add(new Line { Name = name, Text = text, At = Time.unscaledTime, Alpha = 1f });
            while (_lines.Count > MaxHistory)
                _lines.RemoveAt(0);
        }
    }
}
