using System;
using System.Collections.Generic;
using DWMPHorde.Logging;
using Rewired;
using UnityEngine;

namespace DWMPHorde.Audio
{
    /// <summary>
    /// Controller input and live press-to-bind support on top of Darkwood's Rewired runtime.
    /// Supports canonical logical tokens (DpadLeft, DpadRight, DpadUp, DpadDown, LeftStick,
    /// RightStick, LB, RB, LT, RT, A, B, X, Y, Back), optional two-button chords (e.g. LB+DpadUp),
    /// and raw Rewired element fallbacks for non-standard gamepads.
    /// </summary>
    internal static class VoicePadInput
    {
        private const float AxisPressThreshold = 0.65f;
        private const float AxisReleaseThreshold = 0.35f;

        /// <summary>Per-token previous pressed state for reliable rising-edge detection on axes and chords.</summary>
        private static readonly Dictionary<string, bool> _prevPressed = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase); // process-scoped: input edge tracker
        private static readonly Dictionary<string, int> _lastFrame = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // process-scoped: input edge tracker
        private static readonly Dictionary<string, bool> _frameDown = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase); // process-scoped: input edge tracker

        // State for live press-to-bind chord detection (LB / RB held as modifier vs tapped alone).
        private static string _pendingModifier; // process-scoped: menu rebind capture
        private static float _pendingModifierAt; // process-scoped: menu rebind capture

        internal static bool IsUnbound(string token)
        {
            if (string.IsNullOrEmpty(token))
                return true;
            return string.Equals(token, "Off", StringComparison.OrdinalIgnoreCase)
                || string.Equals(token, "None", StringComparison.OrdinalIgnoreCase);
        }

        internal static void ResetBindCapture()
        {
            _pendingModifier = null;
            _pendingModifierAt = 0f;
        }

        /// <summary>True while <paramref name="token"/> is held (or just pressed when <paramref name="down"/> is true).</summary>
        internal static bool Check(string token, bool down)
        {
            if (IsUnbound(token) || !VoiceChatService.PadMode)
                return false;

            int frame = Time.frameCount;
            if (_lastFrame.TryGetValue(token, out int last) && last == frame)
                return down ? (_frameDown.TryGetValue(token, out bool fd) && fd) : (_prevPressed.TryGetValue(token, out bool fp) && fp);

            bool was = _prevPressed.TryGetValue(token, out bool prev) && prev;
            bool now = IsTokenHeld(token, was);
            bool justDown = now && !was;

            if (_prevPressed.Count > 32)
            {
                _prevPressed.Clear();
                _lastFrame.Clear();
                _frameDown.Clear();
            }
            _prevPressed[token] = now;
            _lastFrame[token] = frame;
            _frameDown[token] = justDown;

            return down ? justDown : now;
        }

        private static bool IsTokenHeld(string token, bool wasHeld)
        {
            int plus = token.IndexOf('+');
            if (plus > 0 && plus < token.Length - 1)
            {
                string mod = token.Substring(0, plus);
                string main = token.Substring(plus + 1);
                return IsSingleHeld(mod, wasHeld) && IsSingleHeld(main, wasHeld);
            }
            return IsSingleHeld(token, wasHeld);
        }

        private static bool IsSingleHeld(string token, bool wasHeld)
        {
            try
            {
                InputScript input = Singleton<InputScript>.Instance;
                Rewired.Player rp = input != null ? input.rewiredPlayer : null;
                if (rp == null)
                    return false;

                float threshold = wasHeld ? AxisReleaseThreshold : AxisPressThreshold;
                Joystick joy = ActiveJoystick(rp);
                if (joy != null && TryCheckJoystick(joy, token, threshold, out bool hit))
                    return hit;

                return CheckFallbackAction(rp, token, threshold);
            }
            catch (Exception ex)
            {
                ModLog.Swallowed(ex);
                return false;
            }
        }

        private static Joystick ActiveJoystick(Rewired.Player rp)
        {
            try
            {
                Globals g = Singleton<Globals>.Instance;
                Joystick cur = g != null ? g.currentJoystick as Joystick : null;
                if (cur != null && cur.isConnected)
                    return cur;
                var joys = rp.controllers.Joysticks;
                if (joys != null && joys.Count > 0)
                {
                    for (int i = 0; i < joys.Count; i++)
                    {
                        if (joys[i] != null && joys[i].isConnected)
                            return joys[i];
                    }
                    return joys[0];
                }
            }
            catch (Exception ex)
            {
                ModLog.Swallowed(ex);
            }
            return null;
        }

        private static bool TryCheckJoystick(Joystick joy, string token, float axisThreshold, out bool pressed)
        {
            pressed = false;
            // Raw element tokens captured on non-standard controllers.
            if (token.StartsWith("Btn:", StringComparison.OrdinalIgnoreCase))
            {
                string name = token.Substring(4);
                var buttons = joy.Buttons;
                for (int i = 0; i < buttons.Count; i++)
                {
                    var b = buttons[i];
                    if (b != null && b.elementIdentifier != null
                        && string.Equals(b.elementIdentifier.name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        pressed = b.value;
                        return true;
                    }
                }
                return false;
            }
            if (token.StartsWith("Axis+:", StringComparison.OrdinalIgnoreCase)
                || token.StartsWith("Axis-:", StringComparison.OrdinalIgnoreCase))
            {
                bool pos = token[4] == '+';
                string name = token.Substring(6);
                var axes = joy.Axes;
                for (int i = 0; i < axes.Count; i++)
                {
                    var a = axes[i];
                    if (a != null && a.elementIdentifier != null
                        && string.Equals(a.elementIdentifier.name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        pressed = pos ? a.value >= axisThreshold : a.value <= -axisThreshold;
                        return true;
                    }
                }
                return false;
            }

            // Canonical tokens matched against joystick buttons first, then D-pad/trigger axes.
            var btns = joy.Buttons;
            for (int i = 0; i < btns.Count; i++)
            {
                var b = btns[i];
                if (b == null || b.elementIdentifier == null)
                    continue;
                string canon = CanonicalizeButtonName(b.elementIdentifier.name);
                if (canon != null && string.Equals(canon, token, StringComparison.OrdinalIgnoreCase))
                {
                    pressed = b.value;
                    return true;
                }
            }

            var axList = joy.Axes;
            for (int i = 0; i < axList.Count; i++)
            {
                var a = axList[i];
                if (a == null || a.elementIdentifier == null)
                    continue;
                string posCanon = CanonicalizeAxisName(a.elementIdentifier.name, positive: true);
                if (posCanon != null && string.Equals(posCanon, token, StringComparison.OrdinalIgnoreCase))
                {
                    pressed = a.value >= axisThreshold;
                    return true;
                }
                string negCanon = CanonicalizeAxisName(a.elementIdentifier.name, positive: false);
                if (negCanon != null && string.Equals(negCanon, token, StringComparison.OrdinalIgnoreCase))
                {
                    pressed = a.value <= -axisThreshold;
                    return true;
                }
            }
            return false;
        }

        private static bool CheckFallbackAction(Rewired.Player rp, string token, float axisThreshold)
        {
            switch (token)
            {
                case "DpadLeft": return rp.GetButton("Cycle");
                case "DpadRight": return rp.GetButton("Effects Cycle");
                case "DpadUp": return rp.GetAxisRaw("Dpad Vertical") >= axisThreshold;
                case "DpadDown": return rp.GetAxisRaw("Dpad Vertical") <= -axisThreshold;
                case "LeftStick": return rp.GetButton("Reload");
                case "RightStick": return rp.GetButton("Dodge");
                case "LB": return rp.GetButton("LB");
                case "RB": return rp.GetButton("RB");
                case "RT": return rp.GetButton("RT");
                case "LT": return rp.GetButton("Aim");
                case "A": return rp.GetButton("A");
                case "B": return rp.GetButton("B");
                case "X": return rp.GetButton("X");
                case "Y": return rp.GetButton("Y");
                case "Back": return rp.GetButton("Map");
                default: return false;
            }
        }

        /// <summary>
        /// Polls connected Rewired joysticks during menu rebinding. Supports single buttons,
        /// D-pad/triggers, and optional LB/RB + button chords. Returns true when a bind is chosen,
        /// or sets <paramref name="cancelled"/> / <paramref name="cleared"/> on B / Start.
        /// </summary>
        internal static bool PollForBind(out string token, out bool cancelled, out bool cleared)
        {
            token = null;
            cancelled = false;
            cleared = false;
            try
            {
                InputScript input = Singleton<InputScript>.Instance;
                Rewired.Player rp = input != null ? input.rewiredPlayer : null;
                Joystick joy = rp != null ? ActiveJoystick(rp) : null;
                if (joy == null)
                    return false;

                // Start clears to Off; B cancels when no chord modifier is held.
                var buttons = joy.Buttons;
                for (int i = 0; i < buttons.Count; i++)
                {
                    var b = buttons[i];
                    if (b == null || b.elementIdentifier == null || !b.justPressed)
                        continue;
                    string raw = b.elementIdentifier.name ?? "";
                    if (IsStartButton(raw))
                    {
                        _pendingModifier = null;
                        cleared = true;
                        return false;
                    }
                    string canon = CanonicalizeButtonName(raw);
                    if (_pendingModifier == null && string.Equals(canon, "B", StringComparison.OrdinalIgnoreCase))
                    {
                        cancelled = true;
                        return false;
                    }
                    // Hold LB/RB briefly to allow chords (e.g. LB + DpadUp); releasing alone binds LB/RB.
                    if (_pendingModifier == null && (canon == "LB" || canon == "RB"))
                    {
                        _pendingModifier = canon;
                        _pendingModifierAt = Time.unscaledTime;
                        return false;
                    }
                    string picked = canon ?? ("Btn:" + raw);
                    if (_pendingModifier != null && !string.Equals(picked, _pendingModifier, StringComparison.OrdinalIgnoreCase))
                    {
                        token = _pendingModifier + "+" + picked;
                        _pendingModifier = null;
                        return true;
                    }
                    token = picked;
                    _pendingModifier = null;
                    return true;
                }

                // Check D-pad and trigger axes (ignore analog stick X/Y so stick drift never misfires).
                var axes = joy.Axes;
                for (int i = 0; i < axes.Count; i++)
                {
                    var a = axes[i];
                    if (a == null || a.elementIdentifier == null)
                        continue;
                    string raw = a.elementIdentifier.name ?? "";
                    if (IsAnalogStickAxis(raw))
                        continue;
                    bool posEdge = a.value >= AxisPressThreshold && a.valuePrev < AxisPressThreshold;
                    bool negEdge = a.value <= -AxisPressThreshold && a.valuePrev > -AxisPressThreshold;
                    if (!posEdge && !negEdge)
                        continue;
                    string canon = CanonicalizeAxisName(raw, positive: posEdge);
                    string picked = canon ?? ((posEdge ? "Axis+:" : "Axis-:") + raw);
                    if (_pendingModifier != null)
                    {
                        token = _pendingModifier + "+" + picked;
                        _pendingModifier = null;
                        return true;
                    }
                    token = picked;
                    return true;
                }

                // If LB/RB was tapped and released without pressing a second button, bind LB/RB itself.
                if (_pendingModifier != null && (!IsSingleHeld(_pendingModifier, wasHeld: true) || Time.unscaledTime - _pendingModifierAt > 1.2f))
                {
                    token = _pendingModifier;
                    _pendingModifier = null;
                    return true;
                }
            }
            catch (Exception ex)
            {
                ModLog.Swallowed(ex);
            }
            return false;
        }

        /// <summary>Human-readable label for the settings menu, adapted to Xbox / Sony / Switch where known.</summary>
        internal static string Label(string token)
        {
            if (IsUnbound(token))
                return Loc.T("Off");

            int plus = token.IndexOf('+');
            if (plus > 0 && plus < token.Length - 1)
                return SingleLabel(token.Substring(0, plus)) + " + " + SingleLabel(token.Substring(plus + 1));

            return SingleLabel(token);
        }

        private static string SingleLabel(string token)
        {
            bool sony = IsSonyController();
            switch (token)
            {
                case "DpadLeft": return Loc.T("D-pad left");
                case "DpadRight": return Loc.T("D-pad right");
                case "DpadUp": return Loc.T("D-pad up");
                case "DpadDown": return Loc.T("D-pad down");
                case "LeftStick": return sony ? "L3" : Loc.T("Left stick click");
                case "RightStick": return sony ? "R3" : Loc.T("Right stick click");
                case "LB": return sony ? "L1" : "LB";
                case "RB": return sony ? "R1" : "RB";
                case "LT": return sony ? "L2" : "LT";
                case "RT": return sony ? "R2" : "RT";
                case "Back": return sony ? Loc.T("Share / Touchpad") : Loc.T("View / Back");
                case "A": return sony ? "Cross" : "A";
                case "B": return sony ? "Circle" : "B";
                case "X": return sony ? "Square" : "X";
                case "Y": return sony ? "Triangle" : "Y";
            }
            if (token.StartsWith("Btn:", StringComparison.OrdinalIgnoreCase))
                return token.Substring(4);
            if (token.StartsWith("Axis+:", StringComparison.OrdinalIgnoreCase))
                return token.Substring(6) + " +";
            if (token.StartsWith("Axis-:", StringComparison.OrdinalIgnoreCase))
                return token.Substring(6) + " -";
            return token;
        }

        private static bool IsSonyController()
        {
            try
            {
                Globals g = Singleton<Globals>.Instance;
                string name = g != null && g.currentJoystick != null ? (g.currentJoystick.name ?? "") : "";
                return name.IndexOf("sony", StringComparison.OrdinalIgnoreCase) >= 0
                    || name.IndexOf("playstation", StringComparison.OrdinalIgnoreCase) >= 0
                    || name.IndexOf("dualshock", StringComparison.OrdinalIgnoreCase) >= 0
                    || name.IndexOf("dualsense", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch (Exception ex)
            {
                ModLog.Swallowed(ex);
                return false;
            }
        }

        private static bool IsStartButton(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            string n = name.ToLowerInvariant();
            return n == "start" || n == "options" || n == "menu" || n == "plus"
                || n.Contains("center 2") || n.Contains("start");
        }

        private static bool IsAnalogStickAxis(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            string n = name.ToLowerInvariant();
            return (n.Contains("left stick") || n.Contains("right stick"))
                && !n.Contains("button") && !n.Contains("click");
        }

        private static string CanonicalizeButtonName(string raw)
        {
            if (string.IsNullOrEmpty(raw))
                return null;
            string n = raw.Trim().ToLowerInvariant();
            if (n.Contains("d-pad left") || n.Contains("dpad left")) return "DpadLeft";
            if (n.Contains("d-pad right") || n.Contains("dpad right")) return "DpadRight";
            if (n.Contains("d-pad up") || n.Contains("dpad up")) return "DpadUp";
            if (n.Contains("d-pad down") || n.Contains("dpad down")) return "DpadDown";
            if (n.Contains("left stick") || n == "l3") return "LeftStick";
            if (n.Contains("right stick") || n == "r3") return "RightStick";
            if (n.Contains("left shoulder") || n == "lb" || n == "l1" || n == "left bumper") return "LB";
            if (n.Contains("right shoulder") || n == "rb" || n == "r1" || n == "right bumper") return "RB";
            if (n.Contains("left trigger") || n == "lt" || n == "l2") return "LT";
            if (n.Contains("right trigger") || n == "rt" || n == "r2") return "RT";
            if (n == "back" || n == "view" || n == "select" || n == "share" || n == "minus" || n.Contains("touchpad") || n.Contains("center 1")) return "Back";
            if (n == "a" || n == "cross" || n.Contains("action bottom")) return "A";
            if (n == "b" || n == "circle" || n.Contains("action right")) return "B";
            if (n == "x" || n == "square" || n.Contains("action left")) return "X";
            if (n == "y" || n == "triangle" || n.Contains("action top")) return "Y";
            return null;
        }

        private static string CanonicalizeAxisName(string raw, bool positive)
        {
            if (string.IsNullOrEmpty(raw))
                return null;
            string n = raw.Trim().ToLowerInvariant();
            if (n.Contains("d-pad horizontal") || n.Contains("dpad horizontal") || n.Contains("d-pad x"))
                return positive ? "DpadRight" : "DpadLeft";
            if (n.Contains("d-pad vertical") || n.Contains("dpad vertical") || n.Contains("d-pad y"))
                return positive ? "DpadUp" : "DpadDown";
            if (positive && (n.Contains("left trigger") || n == "lt" || n == "l2"))
                return "LT";
            if (positive && (n.Contains("right trigger") || n == "rt" || n == "r2"))
                return "RT";
            return null;
        }
    }
}
