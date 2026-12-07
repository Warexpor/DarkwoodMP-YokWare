using System;
using DWMPHorde.Logging;
using UnityEngine;

namespace YokWare.VanillaMenu
{
    /// <summary>
    /// Feeds Unity keyboard and clipboard events into a <see cref="TextEditBuffer"/>.
    /// Shared by ChatHud, MapPinOverlay, and VanillaMenu VmTextField.
    /// </summary>
    public static class TextEditInput
    {
        public struct Result
        {
            public bool Submitted;
            public bool Cancelled;
            public bool Changed;
        }

        public static Result Poll(TextEditBuffer buf, int maxLength, Func<char, bool> accept = null,
            bool replaceNewlinesWithSpace = false, bool allowCopy = true)
        {
            var res = new Result();
            if (buf == null)
                return res;

            if (Input.GetKeyDown(KeyCode.Escape))
            {
                res.Cancelled = true;
                return res;
            }
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
            {
                res.Submitted = true;
                return res;
            }

            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)
                || Input.GetKey(KeyCode.LeftCommand) || Input.GetKey(KeyCode.RightCommand);

            if (ctrl && Input.GetKeyDown(KeyCode.A))
            {
                buf.SelectAllText();
                res.Changed = true;
                return res;
            }
            if (ctrl && allowCopy && Input.GetKeyDown(KeyCode.C))
            {
                if (buf.Length > 0)
                {
                    try { GUIUtility.systemCopyBuffer = buf.Text; }
                    catch (Exception ex) { ModLog.Swallowed(ex); }
                }
                return res;
            }
            if (ctrl && Input.GetKeyDown(KeyCode.V))
            {
                string clip = "";
                try { clip = GUIUtility.systemCopyBuffer ?? ""; }
                catch (Exception ex) { ModLog.Swallowed(ex); }
                if (buf.InsertString(clip, maxLength, accept, replaceNewlinesWithSpace))
                    res.Changed = true;
                return res;
            }
            if (Input.GetKeyDown(KeyCode.LeftArrow))
            {
                buf.MoveLeft(ctrl);
                res.Changed = true;
                return res;
            }
            if (Input.GetKeyDown(KeyCode.RightArrow))
            {
                buf.MoveRight(ctrl);
                res.Changed = true;
                return res;
            }
            if (Input.GetKeyDown(KeyCode.Home))
            {
                buf.MoveHome();
                res.Changed = true;
                return res;
            }
            if (Input.GetKeyDown(KeyCode.End))
            {
                buf.MoveEnd();
                res.Changed = true;
                return res;
            }
            if (Input.GetKeyDown(KeyCode.Delete))
            {
                if (buf.Delete(ctrl))
                    res.Changed = true;
                return res;
            }
            if (ctrl && Input.GetKeyDown(KeyCode.Backspace))
            {
                if (buf.Backspace(word: true))
                    res.Changed = true;
                return res;
            }

            string typed = Input.inputString;
            if (!string.IsNullOrEmpty(typed))
            {
                for (int i = 0; i < typed.Length; i++)
                {
                    char c = typed[i];
                    if (c == '\b')
                    {
                        if (buf.Backspace(word: ctrl))
                            res.Changed = true;
                    }
                    else if (c == '\n' || c == '\r')
                    {
                        res.Submitted = true;
                        return res;
                    }
                    else if (!ctrl)
                    {
                        if (buf.Insert(c, maxLength, accept))
                            res.Changed = true;
                    }
                }
            }
            return res;
        }
    }
}
