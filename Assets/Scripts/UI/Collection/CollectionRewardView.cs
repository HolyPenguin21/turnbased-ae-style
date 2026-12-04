using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Game.UI
{
    public sealed class CollectionRewardView : MonoBehaviour
    {
        [SerializeField] private TMP_Text title, subtitle, status, body, primaryLabel;
        [SerializeField] private RectTransform cardsHost;
        [SerializeField] private GameObject bodyRoot;
        [SerializeField] private Button primaryButton;
        private UnityAction primaryAction;

        internal RectTransform CardsHost => cardsHost;
        internal Selectable PrimaryFocus => primaryButton;

        internal void ShowRewards(string heading, string summary, string message)
        {
            SetCardsVisible(true);
            title.text = heading;
            subtitle.text = summary;
            status.text = message;
        }

        internal void ShowSaveError(string message)
        {
            SetCardsVisible(false);
            title.text = "REWARD ERROR";
            body.text = message;
        }

        private void SetCardsVisible(bool visible)
        {
            CollectionUIElements.Clear(cardsHost);
            cardsHost.gameObject.SetActive(visible);
            subtitle.gameObject.SetActive(visible);
            status.gameObject.SetActive(visible);
            bodyRoot.SetActive(!visible);
        }

        internal void SetPrimaryAction(string label, bool interactable, UnityAction action)
        {
            if (primaryAction != null) primaryButton.onClick.RemoveListener(primaryAction);
            primaryAction = action;
            primaryLabel.text = label;
            primaryButton.interactable = interactable;
            primaryButton.onClick.AddListener(action);
        }
    }
}
