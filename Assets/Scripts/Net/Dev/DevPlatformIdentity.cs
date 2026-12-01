using System;
using System.Globalization;

namespace Game.Net.Dev
{
    // Identity of a Dev instance from the command line: "-mpname <nick>" (else the OS user name) and "-mpid <ulong>"
    // (else a random non-zero id). Every instance on one PC needs its own -mpid to keep a stable identity and profile.
    public sealed class DevPlatformIdentity : IPlatformIdentity
    {
        public const string NameArgument = "-mpname", IdArgument = "-mpid";

        public DevPlatformIdentity(string[] commandLineArgs)
        {
            string name = ArgumentValue(commandLineArgs, NameArgument);
            DisplayName = NetProtocol.ClampNickname(string.IsNullOrWhiteSpace(name) ? Environment.UserName : name.Trim());

            string id = ArgumentValue(commandLineArgs, IdArgument);
            ulong value = 0;
            if (id != null && !(ulong.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value != 0))
            {
                ArgumentError = IdArgument + " must be a non-zero whole number, got '" + id + "'.";
                value = 0;
            }
            LocalPeer = new NetPeerId(value != 0 ? value : RandomId());
        }

        public NetPeerId LocalPeer { get; }
        public string DisplayName { get; }

        // The Dev platform has no avatars.
        public object TryGetAvatar(NetPeerId peer) => null;

        // Set when -mpid is present but not a non-zero ulong (DevNetPlatform.TryInitialize reports it).
        internal string ArgumentError { get; }

        // The argument after the flag; null when the flag or its value is missing.
        internal static string ArgumentValue(string[] args, string flag)
        {
            if (args == null) return null;
            for (int i = 0; i + 1 < args.Length; i++)
                if (string.Equals(args[i], flag, StringComparison.Ordinal)) return args[i + 1];
            return null;
        }

        private static ulong RandomId()
        {
            while (true)
            {
                ulong v = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0);
                if (v != 0) return v;
            }
        }
    }
}
