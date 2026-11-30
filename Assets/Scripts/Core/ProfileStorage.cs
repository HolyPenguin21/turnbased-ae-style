using System;
using System.IO;

namespace Game.Core
{
    // The one root of the local profile (collection, campaign, match saves). Offline and Steam: persistentDataPath.
    // A Dev multiplayer instance started with -mpid keeps its own profile under persistentDataPath/DevProfiles/<mpid>,
    // so several instances on one PC never share a collection or saves.
    // Lazy: Application.persistentDataPath must not be read in a static initializer (nor outside Unity in tests).
    public static class ProfileStorage
    {
        public const string DevProfilesFolder = "DevProfiles";

        private static string overrideRoot;

        public static string Root => overrideRoot ?? UnityEngine.Application.persistentDataPath;

        // Called by MultiplayerServices.TryInitialize for a Dev instance, before the collection is first opened.
        internal static void UseDevProfile(string mpid)
        {
            if (string.IsNullOrWhiteSpace(mpid) || mpid.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || mpid.IndexOf('/') >= 0 || mpid.IndexOf('\\') >= 0 || mpid == "." || mpid == "..")
                throw new ArgumentException("A Dev profile id must be a plain folder name.", nameof(mpid));
            string root = Path.Combine(UnityEngine.Application.persistentDataPath, DevProfilesFolder, mpid);
            Directory.CreateDirectory(root);
            overrideRoot = root;
        }

        internal static void ResetForTests() => overrideRoot = null;
    }
}
