using System.Text;

namespace Game.Net.Chat
{
    // What the host accepts as a chat line (Protocol.md §3.8).
    internal static class ChatTextRules
    {
        // Trim; drop control characters (line breaks included); '<' → '‹' so TMP never sees a rich-text tag;
        // cut to NetProtocol.MaxChat; nothing left → null.
        internal static string Sanitize(string text)
        {
            if (text == null) return null;
            var sb = new StringBuilder(text.Length);
            foreach (char ch in text.Trim())
                if (!char.IsControl(ch)) sb.Append(ch == '<' ? '‹' : ch);
            string s = sb.ToString().Trim();
            if (s.Length > NetProtocol.MaxChat) s = s.Substring(0, NetProtocol.MaxChat);
            return s.Length == 0 ? null : s;
        }
    }
}
