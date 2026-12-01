using Game.Net;
using Game.Net.Chat;
using UnityEngine;

namespace Game.Multiplayer
{
    // The chat of the current network session (lobby and match): created when a session starts, closed by
    // MultiplayerServices.Shutdown. The mute list lives in PlayerPrefs, so it outlives sessions and restarts.
    public static class ChatBridge
    {
        public const string MutedPreference = "mp.chat.muted";

        private static ChatService service;
        private static ChatMuteList mutes;

        public static ChatService Service => service;

        // Replaces the previous chat. Host names come from the session roster; a client gets them with each line.
        public static ChatService Start(NetSession session, bool isHost)
        {
            if (session == null) throw new System.ArgumentNullException(nameof(session));
            Stop();
            HostSession host = session as HostSession;
            service = new ChatService(session, isHost, MultiplayerServices.NowMs, Mutes(),
                peer => host?.Roster.Find(peer)?.Name);
            return service;
        }

        public static void Stop()
        {
            ChatService old = service;
            service = null;
            old?.Detach();
        }

        // A system line from the game's events (S08+). Only the host posts them: on a client, or without a chat, no-op.
        public static void PostSystem(string text)
        {
            if (service != null && service.IsHost) service.PostSystem(text);
        }

        public static bool IsMuted(NetPeerId peer) => Mutes().IsMuted(peer);

        // The running chat shares this list, so its Visible changes at once; the caller redraws.
        public static void SetMuted(NetPeerId peer, bool muted)
        {
            if (!peer.IsValid) return;
            ChatMuteList list = Mutes();
            if (muted) list.Mute(peer);
            else list.Unmute(peer);
            PlayerPrefs.SetString(MutedPreference, list.Serialize());
            PlayerPrefs.Save();
        }

        private static ChatMuteList Mutes() =>
            mutes ?? (mutes = ChatMuteList.Parse(PlayerPrefs.GetString(MutedPreference)));
    }
}
