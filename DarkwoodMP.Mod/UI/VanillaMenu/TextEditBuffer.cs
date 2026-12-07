using System;
using System.Text;

namespace YokWare.VanillaMenu
{
    /// <summary>
    /// Shared single-line text editor state with a real caret (Left/Right, Ctrl+Left/Right,
    /// Home/End, Backspace/Ctrl+Backspace, Delete/Ctrl+Delete, Ctrl+A, paste).
    /// Pure C# core so it is unit-tested outside Unity; Unity key handling lives in
    /// <see cref="TextEditInput"/>.
    /// </summary>
    public sealed class TextEditBuffer
    {
        private string _text = "";
        private int _caret;
        private bool _selectAll;

        public string Text => _text;
        public int Length => _text.Length;
        public int Caret => _caret;
        public bool SelectAll => _selectAll;

        public void Reset(string initial = "")
        {
            _text = initial ?? "";
            _caret = _text.Length;
            _selectAll = false;
        }

        public void Clear()
        {
            _text = "";
            _caret = 0;
            _selectAll = false;
        }

        public void SelectAllText()
        {
            _selectAll = _text.Length > 0;
            _caret = _text.Length;
        }

        public void MoveLeft(bool word)
        {
            if (_selectAll)
            {
                _selectAll = false;
                _caret = 0;
                return;
            }
            if (_caret <= 0)
                return;
            if (!word)
            {
                _caret--;
                return;
            }
            _caret = PrevWordBoundary(_text, _caret);
        }

        public void MoveRight(bool word)
        {
            if (_selectAll)
            {
                _selectAll = false;
                _caret = _text.Length;
                return;
            }
            if (_caret >= _text.Length)
                return;
            if (!word)
            {
                _caret++;
                return;
            }
            _caret = NextWordBoundary(_text, _caret);
        }

        public void MoveHome()
        {
            _selectAll = false;
            _caret = 0;
        }

        public void MoveEnd()
        {
            _selectAll = false;
            _caret = _text.Length;
        }

        public bool Backspace(bool word)
        {
            if (_selectAll)
            {
                Clear();
                return true;
            }
            if (_caret <= 0)
                return false;
            int start = word ? PrevWordBoundary(_text, _caret) : _caret - 1;
            _text = _text.Remove(start, _caret - start);
            _caret = start;
            return true;
        }

        public bool Delete(bool word)
        {
            if (_selectAll)
            {
                Clear();
                return true;
            }
            if (_caret >= _text.Length)
                return false;
            int end = word ? NextWordBoundary(_text, _caret) : _caret + 1;
            _text = _text.Remove(_caret, end - _caret);
            return true;
        }

        public bool Insert(char c, int maxLength, Func<char, bool> accept = null)
        {
            if (char.IsControl(c))
                return false;
            if (accept != null && !accept(c))
                return false;
            if (_selectAll)
                Clear();
            if (_text.Length >= maxLength)
                return false;
            _text = _text.Insert(_caret, c.ToString());
            _caret++;
            return true;
        }

        public bool InsertString(string raw, int maxLength, Func<char, bool> accept = null, bool replaceNewlinesWithSpace = false)
        {
            if (string.IsNullOrEmpty(raw))
                return false;
            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (replaceNewlinesWithSpace && (c == '\n' || c == '\r' || c == '\t'))
                    c = ' ';
                if (char.IsControl(c))
                    continue;
                if (accept != null && !accept(c))
                    continue;
                sb.Append(c);
            }
            if (sb.Length == 0)
                return false;
            if (_selectAll)
                Clear();
            int room = maxLength - _text.Length;
            if (room <= 0)
                return false;
            string piece = sb.Length > room ? sb.ToString(0, room) : sb.ToString();
            _text = _text.Insert(_caret, piece);
            _caret += piece.Length;
            return true;
        }

        public string Render(bool caretVisible, bool masked = false)
        {
            string shown = masked ? new string('*', _text.Length) : _text;
            if (_selectAll)
                return "[" + shown + "]";
            if (_caret >= shown.Length)
                return shown + (caretVisible ? "_" : " ");
            return shown.Insert(_caret, caretVisible ? "|" : " ");
        }

        private static int PrevWordBoundary(string s, int pos)
        {
            int i = pos;
            while (i > 0 && char.IsWhiteSpace(s[i - 1]))
                i--;
            while (i > 0 && !char.IsWhiteSpace(s[i - 1]))
                i--;
            return i;
        }

        private static int NextWordBoundary(string s, int pos)
        {
            int i = pos;
            int n = s.Length;
            while (i < n && !char.IsWhiteSpace(s[i]))
                i++;
            while (i < n && char.IsWhiteSpace(s[i]))
                i++;
            return i;
        }
    }
}
