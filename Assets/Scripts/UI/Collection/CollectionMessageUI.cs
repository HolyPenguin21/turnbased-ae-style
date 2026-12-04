using Game.Audio;
using Game.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Game.UI
{
    internal sealed class CollectionMessageUI : MonoBehaviour
    {
        internal const string MessageDialogKey = "Prefabs/Collection/MessageDialog";

        [SerializeField] private TMP_Text body;
        [SerializeField] private ScrollRect scroll;
        [SerializeField] private Button closeButton;

        private GameObject canvasRoot;
        internal static bool IsShowing => UIFocusUtility.Contains<CollectionMessageUI>() || UIFocusUtility.ClosedThisFrame;

        internal static void Show(string message, string title = null)
        {
            var canvas = CollectionUIElements.Canvas("CollectionMessage");
            canvas.GetComponent<Canvas>().sortingOrder = 250;
            var prefab = GameAssetCatalog.Load<GameObject>(MessageDialogKey);
            var dialog = Instantiate(prefab.GetComponent<CollectionMessageUI>(), canvas);
            dialog.Open(canvas.gameObject, title == null ? message : $"<b>{title}</b>\n\n{message}");
        }

        private void Open(GameObject root, string message)
        {
            body.text = message;
            float height = Mathf.Max(1, body.GetPreferredValues(message, scroll.content.rect.width, 10000).y);
            scroll.content.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
            canvasRoot = root;
            SceneUIAudioBinder.BindCreatedRoot(closeButton);
            closeButton.onClick.AddListener(Close);
            UIFocusUtility.SetModal(this, root, ModalBlock.Full, closeButton);
        }

        private void Update()
        {
            if (UIFocusUtility.WasEscapePressed(this)) Close();
        }

        private void Close()
        {
            if (!UIFocusUtility.IsTop(this)) return;
            canvasRoot.SetActive(false);
            Destroy(canvasRoot);
        }

        private void OnDisable() => UIFocusUtility.SetModal(this, null);
    }
}
