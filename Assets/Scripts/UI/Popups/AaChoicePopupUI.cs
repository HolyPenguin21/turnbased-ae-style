using System;
using Game.Saves;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Game.UI
{
    // The Attack/Skip decision a human AA-unit owner gets the instant an enemy air army enters
    // (or a ground army carrying AA discovers) its radius — modelled on EventChoicePopupUI's own
    // "two-button choice, mouse only" shape (see its own comment for why that shape rather than
    // reusing BattleAttackPopupUI's Roll state further: Skip here means "never even roll", not
    // "decline a Luck reroll"). An AI-owned AA unit never sees this at all: Game.Aviation.
    // AviationCombatPresenter routes the decision (PlayerDecisionRouter.Decide), and the AI policy
    // (AaDecisionRequest.SuggestedFire) decides for it. The popup shows an AaChoiceView only.
    public class AaChoicePopupUI : MonoBehaviour, Game.Audio.IInfoSoundSource
    {
        [SerializeField] private GameObject panelRoot;
        [SerializeField] private Image aaUnitArtImage;
        [SerializeField] private Image airArmyArtImage;
        [SerializeField] private TMP_Text descriptionText;
        [SerializeField] private Button attackButton;
        [SerializeField] private Button skipButton;

        public bool IsShowing => isActiveAndEnabled && panelRoot != null && panelRoot.activeInHierarchy;
        private Action _onCancelled;

        // Lets GameTurnController react to this popup opening/closing instead of polling
        // IsShowing every frame (see GameTurnController.InputBlocked), same pattern every other
        // map-level popup already follows.
        public event Action VisibilityChanged;
        public event Action InfoSoundRequested;

        // The view is read from the world by the caller (AaChoiceView.From); this popup reads nothing else of it.
        public void Show(AaChoiceView view, Action onAttack, Action onSkip, Action onCancelled = null)
        {
            bool wasShowing = IsShowing;
            if (view == null)
                return;
            Hide();
            _onCancelled = onCancelled;

            SetArt(aaUnitArtImage, view.AaUnitArtKey);
            SetArt(airArmyArtImage, view.AirPortraitArtKey);
            if (descriptionText != null)
                descriptionText.text = $"{view.AaUnitName} can fire on {view.AirArmyName}.";

            if (attackButton != null)
            {
                Game.UI.UIUtility.ResetRuntimeListeners(attackButton);
                attackButton.onClick.AddListener(() => Resolve(onAttack));
            }
            if (skipButton != null)
            {
                Game.UI.UIUtility.ResetRuntimeListeners(skipButton);
                skipButton.onClick.AddListener(() => Resolve(onSkip));
            }

            if (panelRoot != null)
            {
                panelRoot.SetActive(true);
                panelRoot.transform.SetAsLastSibling();
                UIFocusUtility.SetModal(this, panelRoot, ModalBlock.Decision);
            }
            VisibilityChanged?.Invoke();
            if (!wasShowing && IsShowing) InfoSoundRequested?.Invoke();
        }

        private static void SetArt(Image image, string artKey)
        {
            if (image == null)
                return;
            Sprite art = MatchSaveAssets.ResolveSprite(artKey, required: false);
            image.sprite = art;
            image.gameObject.SetActive(art != null);
        }

        private void Resolve(Action answer)
        {
            _onCancelled = null;
            Hide();
            answer?.Invoke();
        }

        private void OnDisable() => Hide();

        public void Hide()
        {
            var cancelled = _onCancelled;
            _onCancelled = null;
            try
            {
                if (panelRoot != null && panelRoot.activeSelf)
                {
                    panelRoot.SetActive(false);
                    UIFocusUtility.SetModal(this, null);
                    VisibilityChanged?.Invoke();
                }
            }
            finally { cancelled?.Invoke(); }
        }
    }
}
