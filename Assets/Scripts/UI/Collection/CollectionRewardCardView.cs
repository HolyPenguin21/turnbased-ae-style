using Game.Cards;
using Game.Core;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Game.UI
{
    public sealed class CollectionRewardCardView : MonoBehaviour
    {
        [SerializeField] private Button chooseButton;
        [SerializeField] private TMP_Text copyCountLabel, chooseLabel;
        [SerializeField] private Image selectionFrame;
        [SerializeField] private ArmyUnitCardUI preview;

        internal Selectable ChoiceFocus => chooseButton;

        internal void Bind(CardDefinition card, string key, int owned, GameConfig config, bool selected, UnityAction choose)
        {
            preview.SetupPreview(card, config, onClick: null);
            copyCountLabel.text = card == null ? $"Owned: {owned}\n{key}" : $"Owned: {owned} / {DeckRules.CopyLimit(card)}";
            chooseButton.gameObject.SetActive(choose != null);
            selectionFrame.enabled = selected;
            chooseLabel.text = selected ? "SELECTED" : "SELECT";
            if (choose != null)
                chooseButton.onClick.AddListener(() =>
                {
                    if (isActiveAndEnabled) choose();
                });
        }
    }
}
