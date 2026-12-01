#if STEAMWORKS_NET
using System;
using System.Collections.Generic;
using Steamworks;
using UnityEngine;

namespace Game.Net.Steam
{
    // The signed-in Steam user, plus Steam avatars of other peers. Created after SteamAPI.Init succeeded.
    public sealed class SteamPlatformIdentity : IPlatformIdentity, IDisposable
    {
        private readonly Dictionary<ulong, Texture2D> avatars = new Dictionary<ulong, Texture2D>();
        private Callback<AvatarImageLoaded_t> avatarLoaded;

        public SteamPlatformIdentity()
        {
            LocalPeer = new NetPeerId(SteamUser.GetSteamID().m_SteamID);
            DisplayName = NetProtocol.ClampNickname(SteamFriends.GetPersonaName());
        }

        public NetPeerId LocalPeer { get; }
        public string DisplayName { get; }

        // The peer's large Steam avatar, cached per peer. Null while Steam is still downloading it (call again later:
        // the image is cached when AvatarImageLoaded_t arrives) or when the peer has no avatar.
        object IPlatformIdentity.TryGetAvatar(NetPeerId peer) => TryGetAvatar(peer);

        public Texture2D TryGetAvatar(NetPeerId peer)
        {
            if (!peer.IsValid) return null;
            if (avatars.TryGetValue(peer.Value, out Texture2D cached)) return cached;
            int image = SteamFriends.GetLargeFriendAvatar(new CSteamID(peer.Value));
            if (image == -1)
            {
                if (avatarLoaded == null) avatarLoaded = Callback<AvatarImageLoaded_t>.Create(OnAvatarLoaded);
                return null;
            }
            return image > 0 ? Cache(peer.Value, image) : null;
        }

        public void Dispose()
        {
            avatarLoaded?.Dispose();
            avatarLoaded = null;
            foreach (Texture2D texture in avatars.Values)
                if (texture != null) UnityEngine.Object.Destroy(texture);
            avatars.Clear();
        }

        private void OnAvatarLoaded(AvatarImageLoaded_t loaded)
        {
            ulong id = loaded.m_steamID.m_SteamID;
            if (loaded.m_iImage > 0 && !avatars.ContainsKey(id)) Cache(id, loaded.m_iImage);
        }

        private Texture2D Cache(ulong id, int image)
        {
            Texture2D texture = ToTexture(image);
            if (texture != null) avatars[id] = texture;
            return texture;
        }

        // Steam images are RGBA rows from the top; Texture2D rows go from the bottom.
        private static Texture2D ToTexture(int image)
        {
            if (!SteamUtils.GetImageSize(image, out uint width, out uint height) || width == 0 || height == 0) return null;
            int rowBytes = (int)width * 4;
            var rgba = new byte[rowBytes * (int)height];
            if (!SteamUtils.GetImageRGBA(image, rgba, rgba.Length)) return null;
            var flipped = new byte[rgba.Length];
            for (int row = 0; row < height; row++)
                Buffer.BlockCopy(rgba, row * rowBytes, flipped, ((int)height - 1 - row) * rowBytes, rowBytes);
            var texture = new Texture2D((int)width, (int)height, TextureFormat.RGBA32, false);
            texture.LoadRawTextureData(flipped);
            texture.Apply();
            return texture;
        }
    }
}
#endif
