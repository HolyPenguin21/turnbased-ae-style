using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.Progression;
using Game.Turns;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Game.UI
{
    public sealed class CollectionRewardUI : MonoBehaviour
    {
        internal const string RewardPanelKey = "Prefabs/Rewards/CollectionRewards";
        internal const string RewardCardKey = "Prefabs/Rewards/CollectionRewardCard";
        private GameTurnController turns;
        private GameConfig config;
        private RectTransform canvas;
        private CollectionRewardView view;
        private CollectionRewardCardView cardTemplate;
        private readonly HashSet<string> selection = new HashSet<string>();
        private MatchResultOperation operation;
        private Action resumedOnClosed;
        private string displayedMatchId, focusedKey;

        public void Configure(GameTurnController controller, GameConfig gameConfig)
        {
            if (turns != null) turns.MatchResultReady -= OnMatchResultReady;
            turns = controller;
            config = gameConfig;
            turns.MatchResultReady += OnMatchResultReady;
            OnMatchResultReady();
        }

        public void Resume(GameConfig gameConfig)
        {
            var resumed = MatchResultOperation.Open(gameConfig, MatchResultOrigin.MainMenu);
            resumed.Advance();
            Present(gameConfig, resumed, null);
            if (resumed.Current.Stage != MatchResultStage.MenuNotice && !string.IsNullOrWhiteSpace(ProgressionContext.Notice))
                CollectionMessageUI.Show(ProgressionContext.Notice, "COLLECTION NOTICE");
        }

        internal void Present(GameConfig gameConfig, MatchResultOperation result, Action onClosed)
        {
            config = gameConfig;
            operation = result;
            resumedOnClosed = onClosed;
            Draw();
        }

        internal void ClearPresentation()
        {
            operation = null;
            resumedOnClosed = null;
            Close();
        }

        private void OnMatchResultReady()
        {
            operation = turns.ResultOperation;
            Draw();
        }

        private bool IsCurrent(MatchResultOperation displayed) => isActiveAndEnabled
            && ReferenceEquals(operation, displayed) && (turns == null || ReferenceEquals(turns.ResultOperation, displayed));

        private void Draw()
        {
            var displayed = operation;
            if (displayed == null) { Close(); return; }
            if (!IsCurrent(displayed)) return;
            var state = displayed.Current;
            if (state.Stage == MatchResultStage.MenuNotice)
            {
                ClearPresentation();
                CollectionMessageUI.Show(state.Error, "REWARD UNAVAILABLE");
                return;
            }
            if (state.Stage != MatchResultStage.Retry && state.Reward == null)
            {
                CompletePresentation();
                return;
            }

            EnsureView();
            Selectable focus = view.PrimaryFocus;
            if (state.Stage == MatchResultStage.Retry) DrawRetry(displayed, state);
            else focus = DrawRewards(displayed, state);

            UIFocusUtility.SetModal(this, canvas.gameObject, ModalBlock.Full, view.PrimaryFocus);
            if (UIFocusUtility.IsTop(this)) focus.Select();
        }

        private void EnsureView()
        {
            if (canvas != null) return;
            canvas = CollectionUIElements.Canvas("CollectionRewards", new Vector2(1920, 1080));
            view = Instantiate(GameAssetCatalog.Load<GameObject>(RewardPanelKey).GetComponent<CollectionRewardView>(), canvas);
            cardTemplate = GameAssetCatalog.Load<GameObject>(RewardCardKey).GetComponent<CollectionRewardCardView>();
        }

        private void DrawRetry(MatchResultOperation displayed, MatchResultView state)
        {
            view.ShowSaveError(state.Error);
            view.SetPrimaryAction("RETRY", true, BindAction(displayed, state, () => displayed.Advance()));
        }

        private Selectable DrawRewards(MatchResultOperation displayed, MatchResultView state)
        {
            var reward = state.Reward;
            if (displayedMatchId != reward.MatchId)
            {
                displayedMatchId = reward.MatchId;
                selection.Clear();
                focusedKey = null;
            }

            var keys = reward.Keys;
            if (!reward.Claimed) selection.RemoveWhere(key => !keys.Contains(key));
            int required = reward.RequiredSelectionCount;
            string status = state.Error;
            if (string.IsNullOrEmpty(status) && reward.UnavailableCount > 0)
                status = $"{reward.UnavailableCount} reward cards are no longer available.";
            string title = reward.Outcome == MatchOutcome.Victory ? "VICTORY" : "DEFEAT";
            string summary = reward.Claimed ? "REWARD ACQUIRED" : $"Choose {required} rewards - selected {selection.Count}/{required}";
            if (keys.Count == 0) summary = "No eligible rewards remain.";
            view.ShowRewards(title, summary, status ?? string.Empty);

            var collection = ProgressionContext.Collection;
            Selectable firstChoice = null, focusedChoice = null;
            foreach (string key in keys)
            {
                var cell = Instantiate(cardTemplate, view.CardsHost);
                var choose = reward.Claimed ? null : BindAction(displayed, state, () => ToggleSelection(key, required));
                cell.Bind(collection.Rules.Resolve(key), key, collection.Owned(key), config,
                    !reward.Claimed && selection.Contains(key), choose);
                if (reward.Claimed) continue;
                if (firstChoice == null) firstChoice = cell.ChoiceFocus;
                if (focusedKey == key) focusedChoice = cell.ChoiceFocus;
            }

            if (reward.Claimed)
                view.SetPrimaryAction("CONTINUE", true, BindAction(displayed, state, () => displayed.Dismiss(reward.MatchId)));
            else
                view.SetPrimaryAction("CONFIRM REWARDS", selection.Count == required,
                    BindAction(displayed, state, () => displayed.Claim(reward.MatchId, selection)));
            return focusedChoice ?? firstChoice ?? view.PrimaryFocus;
        }

        private void ToggleSelection(string key, int required)
        {
            focusedKey = key;
            if (!selection.Remove(key) && selection.Count < required) selection.Add(key);
        }

        private UnityAction BindAction(MatchResultOperation displayed, MatchResultView state, Action action)
        {
            return () =>
            {
                if (!IsCurrent(displayed) || !ReferenceEquals(state, displayed.Current)
                    || !UIFocusUtility.CanHandleInput(this)) return;
                action();
                Draw();
            };
        }

        private void CompletePresentation()
        {
            var callback = resumedOnClosed;
            resumedOnClosed = null;
            Close();
            callback?.Invoke();
        }

        private void Close()
        {
            UIFocusUtility.SetModal(this, null);
            if (canvas != null)
            {
                canvas.gameObject.SetActive(false);
                Destroy(canvas.gameObject);
            }
            canvas = null;
            view = null;
        }

        private void OnEnable()
        {
            if (turns != null) OnMatchResultReady();
            else Draw();
        }

        private void OnDisable() => Close();

        private void OnDestroy()
        {
            if (turns != null) turns.MatchResultReady -= OnMatchResultReady;
            Close();
        }
    }
}
