using System;
using Game.Net;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Game.UI
{
    // One chat line of ChatPanelUI's pool (Docs/Multiplayer/UI_Assembly.md §3). NameButton covers the sender's name
    // and opens the mute menu; it is shown only for other players' lines.
    public sealed class ChatMessageRowUI : MonoBehaviour, ICanvasRaycastFilter
    {
        [SerializeField] private TMP_Text text;
        [SerializeField] private Button nameButton;

        private NetPeerId namePeer;
        private Action<NetPeerId> nameClicked;

        private void Awake()
        {
            if (nameButton != null) nameButton.onClick.AddListener(OnNameClicked);
        }

        // namePeer None = no name to click (a system line or this machine's own).
        internal void Show(string richText, NetPeerId namePeer, Action<NetPeerId> onNameClicked, TMP_FontAsset font)
        {
            this.namePeer = namePeer;
            nameClicked = onNameClicked;
            if (text != null)
            {
                if (font != null && text.font != font) text.font = font;
                text.SetText(richText);
            }
            if (nameButton != null) nameButton.gameObject.SetActive(namePeer.IsValid);
        }

        public bool IsRaycastLocationValid(Vector2 screenPoint, Camera eventCamera) =>
            namePeer.IsValid && text != null && TMP_TextUtilities.FindIntersectingLink(text, screenPoint, eventCamera) != -1;

        private void OnNameClicked()
        {
            if (namePeer.IsValid) nameClicked?.Invoke(namePeer);
        }
    }
}
