using System;
using Game.Net;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Game.UI
{
    // One lobby in the browser list (prefab LobbyBrowserRow). Layout and colours are the prefab's; this only fills
    // texts and toggles the icons. The row's Button selects it.
    public sealed class LobbyBrowserRowUI : MonoBehaviour
    {
        [SerializeField] private Image lockIcon;
        [SerializeField] private Image friendIcon;            // optional
        [SerializeField] private TMP_Text nameText, hostText, playersText, mapText, timerText, inGameText;
        [SerializeField] private Image selectedHighlight;
        [SerializeField] private Button button;
        [SerializeField] private Button rejoinButton;         // optional: S18b, hidden until then

        public LobbyInfo Lobby { get; private set; }
        public event Action<LobbyBrowserRowUI> Selected;

        private void Awake()
        {
            if (button != null) button.onClick.AddListener(() => Selected?.Invoke(this));
        }

        public void Bind(LobbyInfo lobby)
        {
            Lobby = lobby;
            if (lobby == null) return;
            if (lockIcon != null) lockIcon.gameObject.SetActive(lobby.HasPassword);
            if (friendIcon != null) friendIcon.gameObject.SetActive(lobby.IsFriendLobby);
            Set(nameText, string.IsNullOrEmpty(lobby.Name) ? "Lobby" : lobby.Name);
            Set(hostText, lobby.HostName ?? "");
            Set(playersText, lobby.Players + "/" + lobby.Max);
            Set(mapText, string.IsNullOrEmpty(lobby.Biome) ? lobby.Map ?? "" : (lobby.Map ?? "") + " · " + lobby.Biome);
            Set(timerText, TimerLabel(lobby.TimerSeconds));
            if (inGameText != null) inGameText.gameObject.SetActive(lobby.InGame);
            if (rejoinButton != null) rejoinButton.gameObject.SetActive(false);
        }

        public void SetSelected(bool selected)
        {
            if (selectedHighlight != null) selectedHighlight.enabled = selected;
        }

        // "Off", "2 min", ...: the turn timer of the lobby (seconds; 0 = off).
        internal static string TimerLabel(int seconds) => seconds <= 0 ? "Off" : (seconds / 60) + " min";

        private static void Set(TMP_Text text, string value)
        {
            if (text != null) text.text = value;
        }
    }
}
