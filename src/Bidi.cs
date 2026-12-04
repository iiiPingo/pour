using System;
using System.Collections.Generic;
using System.Globalization;

namespace Pour
{
    // Splits text into runs for drawing with two fonts: Arabic letters in Noto Sans Arabic,
    // everything else in Lexend (Noto's Arabic font has no Latin letters). Each run also gets a
    // direction, and VisualOrder puts the runs left to right the way Windows' bidi algorithm would
    // for one line of plain text (no embedding marks). Pure logic, tested off Windows.
    static class Bidi
    {
        public struct Run
        {
            public int Start, Length;
            public bool Arabic;   // draw with the Arabic font
            public bool Rtl;      // reads right to left
            public string Of(string t) => t.Substring(Start, Length);
            public override string ToString() => (Arabic ? "A" : "L") + (Rtl ? "<" : ">") + Start + "+" + Length;
        }

        // drawn with Noto Sans Arabic
        public static bool IsArabic(char c) =>
            (c >= '\u0600' && c <= '\u06FF') || (c >= '\u0750' && c <= '\u077F') || (c >= '\u08A0' && c <= '\u08FF')
            || (c >= '\uFB50' && c <= '\uFDFF') || (c >= '\uFE70' && c <= '\uFEFF');

        static bool IsRtlLetter(char c) => IsArabic(c) || (c >= '\u0590' && c <= '\u05FF') || (c >= '\uFB1D' && c <= '\uFB4F');

        // 1 = strong left to right, -1 = strong right to left, 0 = neutral (spaces, punctuation, symbols)
        static int Strong(char c)
        {
            if (IsRtlLetter(c)) return IsArabic(c) && !char.IsLetterOrDigit(c) && !IsArabicMark(c) ? 0 : -1;
            if (char.IsLetterOrDigit(c)) return 1;
            return 0;
        }

        // Arabic punctuation stays neutral so it follows the text around it; harakat are part of the letter
        static bool IsArabicMark(char c) => char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark;

        public static bool HasArabic(string t)
        {
            if (string.IsNullOrEmpty(t)) return false;
            foreach (char c in t) if (IsArabic(c)) return true;
            return false;
        }

        public static bool HasRtl(string t)
        {
            if (string.IsNullOrEmpty(t)) return false;
            foreach (char c in t) if (IsRtlLetter(c)) return true;
            return false;
        }

        // the paragraph reads right to left when its first strong letter does
        public static bool RtlParagraph(string t)
        {
            if (string.IsNullOrEmpty(t)) return false;
            foreach (char c in t)   // letters only: digits and punctuation don't decide it
            {
                if (IsRtlLetter(c) && Strong(c) < 0) return true;
                if (char.IsLetter(c)) return false;
            }
            return false;
        }

        public static List<Run> Runs(string t, out bool rtl)
        {
            rtl = RtlParagraph(t);
            var runs = new List<Run>();
            if (string.IsNullOrEmpty(t)) return runs;
            int n = t.Length;
            var dir = new int[n];
            for (int i = 0; i < n; i++) dir[i] = Strong(t[i]);
            // a neutral stretch takes the direction on both sides when they agree, else the paragraph's
            int para = rtl ? -1 : 1;
            for (int i = 0; i < n;)
            {
                if (dir[i] != 0) { i++; continue; }
                int j = i;
                while (j < n && dir[j] == 0) j++;
                // a surrogate pair (emoji) is neutral as a whole; nothing to split here
                int before = i > 0 ? dir[i - 1] : para, after = j < n ? dir[j] : para;
                int d = before == after ? before : para;
                for (int k = i; k < j; k++) dir[k] = d;
                i = j;
            }
            // font: Arabic letters, plus spaces and Arabic punctuation inside right-to-left Arabic text
            var arabic = new bool[n];
            for (int i = 0; i < n; i++)
            {
                char c = t[i];
                if (IsArabic(c)) arabic[i] = true;
                else if (c == ' ' && dir[i] < 0) arabic[i] = true;
            }
            int start = 0;
            for (int i = 1; i <= n; i++)
            {
                bool cut = i == n || arabic[i] != arabic[start] || (dir[i] < 0) != (dir[start] < 0);
                if (!cut) continue;
                // never cut between the two halves of a surrogate pair
                if (i < n && char.IsLowSurrogate(t[i])) continue;
                runs.Add(new Run { Start = start, Length = i - start, Arabic = arabic[start], Rtl = dir[start] < 0 });
                start = i;
            }
            return runs;
        }

        // the runs from left to right on screen (Unicode bidi rule L2 with levels 0-2)
        public static List<Run> VisualOrder(List<Run> logical, bool rtl)
        {
            var runs = new List<Run>(logical);
            var lv = new List<int>(runs.Count);
            foreach (var r in runs) lv.Add(rtl ? (r.Rtl ? 1 : 2) : (r.Rtl ? 1 : 0));
            int max = 0;
            foreach (int l in lv) max = Math.Max(max, l);
            for (int level = max; level >= 1; level--)
            {
                for (int i = 0; i < runs.Count;)
                {
                    if (lv[i] < level) { i++; continue; }
                    int j = i;
                    while (j < runs.Count && lv[j] >= level) j++;
                    runs.Reverse(i, j - i);
                    lv.Reverse(i, j - i);
                    i = j;
                }
            }
            return runs;
        }

        // the first n characters, never splitting a surrogate pair, without trailing spaces
        public static string Prefix(string t, int n)
        {
            n = Math.Max(0, Math.Min(n, t.Length));
            if (n > 0 && n < t.Length && char.IsLowSurrogate(t[n])) n--;
            return t.Substring(0, n).TrimEnd();
        }
    }
}
