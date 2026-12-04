using System;
using System.Collections;
using System.Collections.Generic;
using Game.Core;
using Game.Economy;
using Game.Map;
using Game.Multiplayer;
using Game.Players;
using Game.Turns;
using UnityEngine;
using UnityEngine.UI;

namespace Game.UI
{
    // Phase 1 of every turn: everyone rolls InitiativeRules.BaseTokens plus any purchased bonus
    // tokens, highest score goes first, and tied players visibly reroll until the tie is broken
    // (see TurnOrderResolver). One TokenRowUI per player is spawned fresh each turn.
    public class TurnOrderPopupUI : MonoBehaviour
    {
        [SerializeField] private GameObject panelRoot;
        [SerializeField] private Transform rowContainer;
        [SerializeField] private TokenRowUI rowPrefab;
        [SerializeField] private Button rollButton;
        [SerializeField] private Button continueButton;
        [SerializeField] private InitiativeBuyPanelUI buyPanel;
        // Player-facing "auto-press Roll/Continue for me" checkbox (AutoRoll_Checkbox, under
        // TurnOrderPopup) — same principle as BattleAttackPopupUI's own Autoroll_Toggle,
        // persisted via PlayerPrefs. One toggle gates two delayed auto-presses: Roll once this
        // popup is shown, then Continue once the roll has produced a winner (see Show/RollAll).
        [SerializeField] private Toggle autoRollToggle;
        [SerializeField] private float autoRollDelay = 0.75f;
        [SerializeField] private float autoContinueDelay = 0.5f;
        private const string AutoRollPrefKey = "TurnOrderPopup.AutoRollEnabled";

        private readonly List<TokenRowUI> _rows = new List<TokenRowUI>();
        private readonly Dictionary<PlayerSetupData, TokenRowUI> _rowByPlayer = new Dictionary<PlayerSetupData, TokenRowUI>();
        private List<PlayerSetupData> _players;
        private List<PlayerSetupData> _pendingOrder;
        // The human whose purchases the buy panel currently shows.
        private PlayerSetupData _buyer;
        // Hotseat: humans buy one after another (curtain -> panel -> Continue), then one roll.
        private bool _hotseatBuying;
        // Online host (S13b): the remote humans' purchases still open on their machines; the roll waits for all of them.
        private int _remoteBuying;
        // Online owner (S13b): this popup shows only the purchase the host asked of this machine's player.
        private bool _remotePurchase;
        // The purchases of the current Show: cancelled by the next Show, by Hide and by a new match.
        private MatchDecision _purchases;
        private Action<List<PlayerSetupData>> _onResolved;
        // A message to a player (GameTurnController.NotifyPlayer): shown now, or queued for that player's turn.
        private Action<PlayerSetupData, string> _notify;

        public const string PurchaseRejectedText = "Initiative purchase was rejected";

        private void Awake()
        {
            if (autoRollToggle != null)
            {
                autoRollToggle.SetIsOnWithoutNotify(PlayerPrefs.GetInt(AutoRollPrefKey, 0) != 0);
                autoRollToggle.onValueChanged.AddListener(OnAutoRollToggleChanged);
            }
        }

        private static void OnAutoRollToggleChanged(bool isOn)
        {
            PlayerPrefs.SetInt(AutoRollPrefKey, isOn ? 1 : 0);
            PlayerPrefs.Save();
        }

        private bool IsAutoRollEnabled => autoRollToggle != null && autoRollToggle.isOn;

        // Space does whichever of Roll/Continue is currently showing — only one of the two is
        // ever active at once (see Show/RollAll), so no ambiguity about which it means.
        private void Update()
        {
            if (panelRoot != null && !panelRoot.activeSelf)
                return;
            if (!UIFocusUtility.WasSpacePressed(this))
                return;

            Game.Audio.GameAudioManager.Instance?.PlayClick();
            if (rollButton != null && rollButton.gameObject.activeSelf)
                RollAll();
            else if (continueButton != null && continueButton.gameObject.activeSelf)
                continueButton.onClick.Invoke();
        }

        // notify: a message to a player (the host's rejected remote purchase, S13b); null = none.
        public void Show(List<PlayerSetupData> players, Action<List<PlayerSetupData>> onResolved,
            Action<PlayerSetupData, string> notify = null)
        {
            // Stops a still-pending auto-Roll/auto-Continue coroutine from a PREVIOUS Show() on
            // this same (reused) popup instance from firing against the fresh turn set up below.
            StopAllCoroutines();
            _purchases?.Cancel();
            _purchases = new MatchDecision();
            _remoteBuying = 0;
            _remotePurchase = false;

            _players = players;
            _onResolved = onResolved;
            _notify = notify;
            _pendingOrder = null;

            ClearRows();
            if (rowContainer != null && rowPrefab != null)
            {
                foreach (PlayerSetupData player in players)
                {
                    TokenRowUI row = Instantiate(rowPrefab, rowContainer);
                    Game.Audio.SceneUIAudioBinder.BindCreatedRoot(row);
                    row.SetPlayer(player, TurnOrderResolver.TokenCountFor(player));
                    _rows.Add(row);
                    _rowByPlayer[player] = row;
                }
            }

            if (panelRoot != null)
                panelRoot.SetActive(true);
                UIFocusUtility.SetModal(this, panelRoot, ModalBlock.Decision);

            var buyers = players.FindAll(p => p != null && p.IsLocalHuman && !p.IsEliminated);
            if (buyers.Count > 1 && PlayerDecisionRouter.Handoff != null)
            {
                StartCoroutine(HotseatPurchases(buyers));
                return;
            }
            ShowBuyPanel(players);

            if (continueButton != null)
                continueButton.gameObject.SetActive(false);

            // Online host: every remote human buys at the same time on their own machine (S13b).
            var remoteBuyers = players.FindAll(p => p != null && p.Control == PlayerControl.RemoteHuman && !p.IsEliminated);
            if (remoteBuyers.Count > 0)
            {
                if (rollButton != null) rollButton.gameObject.SetActive(false);
                _remoteBuying = remoteBuyers.Count;
                foreach (PlayerSetupData buyer in remoteBuyers)
                    StartCoroutine(RemotePurchase(buyer, _purchases));
                return;
            }

            ShowRollButton();
        }

        // One remote human's purchase (PlayerDecisionRouter.Decide, Remote route): their machine gets a draft of the
        // stock this world holds now and answers with the contributions made, which are applied here one by one. A
        // timeout buys nothing (the AI policy of a human: no purchase). The roll shows once the last one is closed.
        private IEnumerator RemotePurchase(PlayerSetupData buyer, MatchDecision purchases)
        {
            PlayerRoot root = PlayerRootRegistry.FindFor(buyer);
            if (root != null)
                yield return PlayerDecisionRouter.Decide<IReadOnlyList<ResourceType>>(buyer,
                $"Initiative purchase: {buyer.Nickname}", DecisionKind.InitiativePurchase,
                remotePayload: () => DecisionPayloads.EncodeInitiative(DecisionPayloads.InitiativeDraftOf(root)),
                presentLocally: done => ShowBuyPanelAndWaitContinue(buyer, purchases, done),
                aiChoice: () => Array.Empty<ResourceType>(), decodeRemote: DecisionPayloads.DecodeContributions,
                onChoice: contributions => ApplyRemoteContributions(buyer, root, contributions),
                cancelled: () => !purchases.IsPending);
            if (!purchases.IsPending) yield break;
            if (--_remoteBuying == 0) ShowRollButton();
        }

        private void ApplyRemoteContributions(PlayerSetupData buyer, PlayerRoot root, IReadOnlyList<ResourceType> contributions)
        {
            if (!ApplyContributions(root, contributions))
            {
                Debug.LogWarning($"[Initiative] {buyer.Nickname}'s purchase was rejected: {contributions.Count} contribution(s) do not fit their stock");
                _notify?.Invoke(buyer, PurchaseRejectedText);
            }
            if (_rowByPlayer.TryGetValue(buyer, out TokenRowUI row))
                row.SetPlayer(buyer, TurnOrderResolver.TokenCountFor(buyer));
        }

        // The contributions in order, each through PlayerRoot's own purchase; the first that does not go through
        // refunds the ones already made, last first, and the whole choice is rejected (Protocol.md §3.5).
        internal static bool ApplyContributions(PlayerRoot root, IReadOnlyList<ResourceType> contributions)
        {
            if (root == null) return false;
            if (contributions == null) return true;
            for (int i = 0; i < contributions.Count; i++)
            {
                if (root.PurchaseInitiativeToken(contributions[i])) continue;
                for (int j = i - 1; j >= 0; j--) root.RefundLastInitiativeToken(contributions[j]);
                return false;
            }
            return true;
        }

        // Online owner (S13b): the purchase the host asked of this machine's player, on a draft of the host's stock
        // (DraftInitiativePurchase) — the panel and Continue only, no rows and no roll. Continue gives the contributions
        // made; HideRemotePurchase (the host closed the decision) or Hide closes it without an answer.
        public void ShowRemotePurchase(IInitiativePurchase draft, Action<IReadOnlyList<ResourceType>> done)
        {
            Hide();
            _remotePurchase = true;
            MatchDecision decision = _purchases = new MatchDecision();
            if (panelRoot != null)
            {
                panelRoot.SetActive(true);
                UIFocusUtility.SetModal(this, panelRoot, ModalBlock.Decision);
            }
            if (rollButton != null) rollButton.gameObject.SetActive(false);
            ShowPurchase(null, draft);
            if (continueButton == null) return;
            ShowContinueButton(() =>
            {
                if (!decision.TryComplete()) return;
                IReadOnlyList<ResourceType> contributions = draft != null
                    ? new List<ResourceType>(draft.SessionContributions) : (IReadOnlyList<ResourceType>)Array.Empty<ResourceType>();
                Hide();
                done?.Invoke(contributions);
            });
        }

        public void HideRemotePurchase()
        {
            if (_remotePurchase) Hide();
        }

        // Roll is pressed by the player (or auto-pressed after a delay when the toggle is on).
        private void ShowRollButton()
        {
            if (rollButton != null)
            {
                rollButton.gameObject.SetActive(true);
                Game.UI.UIUtility.ResetRuntimeListeners(rollButton);
                rollButton.onClick.AddListener(RollAll);
            }
            if (IsAutoRollEnabled)
                StartCoroutine(AutoRollAfterDelay());
        }

        private void ShowContinueButton(UnityEngine.Events.UnityAction onContinue)
        {
            continueButton.gameObject.SetActive(true);
            Game.UI.UIUtility.ResetRuntimeListeners(continueButton);
            continueButton.onClick.AddListener(onContinue);
        }

        private IEnumerator AutoRollAfterDelay()
        {
            if (autoRollDelay > 0f)
                yield return new WaitForSeconds(autoRollDelay);
            if (rollButton != null && rollButton.gameObject.activeSelf)
                RollAll();
        }

        private IEnumerator AutoContinueAfterDelay(List<PlayerSetupData> order)
        {
            if (autoContinueDelay > 0f)
                yield return new WaitForSeconds(autoContinueDelay);
            if (continueButton != null && continueButton.gameObject.activeSelf)
                Finish(order);
        }

        // Only the seated human buys tokens through this panel. AI purchases are already
        // applied by InitiativeCoordinatorV2 before Show is called.
        private void ShowBuyPanel(List<PlayerSetupData> players)
        {
            PlayerSetupData seat = LocalSeat.Current;
            ShowBuyPanelFor(seat != null && players.Contains(seat) ? seat : null);
        }

        // The purchase shown (null: the panel hides and keeps nothing).
        private IInitiativePurchase ShowBuyPanelFor(PlayerSetupData human)
        {
            if (buyPanel == null)
            {
                _buyer = human;
                return null;
            }
            PlayerRoot root = human != null && human.IsHuman ? PlayerRootRegistry.FindFor(human) : null;
            IInitiativePurchase purchase = root != null ? new PlayerRootInitiativePurchase(root) : null;
            ShowPurchase(human, purchase);
            return purchase;
        }

        private void ShowPurchase(PlayerSetupData human, IInitiativePurchase purchase)
        {
            _buyer = human;
            if (buyPanel == null)
                return;
            buyPanel.TokenCountChanged -= OnBuyPanelTokenCountChanged;
            buyPanel.TokenCountChanged += OnBuyPanelTokenCountChanged;
            buyPanel.Show(purchase);
        }

        // Hotseat: every local human takes the screen and buys in turn; the shared roll starts
        // only after the last one pressed Continue. Final token counts are public, as at a roll.
        // Each purchase is the buyer's decision (PlayerDecisionRouter.Decide); the next buyer's
        // curtain, then the turn's, follows, so the screen is not given back in between.
        private IEnumerator HotseatPurchases(List<PlayerSetupData> buyers)
        {
            _hotseatBuying = true;
            if (rollButton != null) rollButton.gameObject.SetActive(false);
            MatchDecision purchases = _purchases;
            foreach (PlayerSetupData buyer in buyers)
            {
                yield return PlayerDecisionRouter.Decide<IReadOnlyList<ResourceType>>(buyer,
                    $"Initiative purchase: {buyer.Nickname}", DecisionKind.InitiativePurchase, remotePayload: null,
                    presentLocally: done => ShowBuyPanelAndWaitContinue(buyer, purchases, done),
                    aiChoice: () => Array.Empty<ResourceType>(), decodeRemote: null,
                    // A local buyer spent through the panel already (PlayerRootInitiativePurchase); a remote
                    // buyer's contributions are applied by RemotePurchase.
                    onChoice: contributions => { },
                    cancelled: () => !purchases.IsPending, returnScreen: false);
                if (!purchases.IsPending) yield break;
            }
            _hotseatBuying = false;
            ShowBuyPanelFor(null);
            ShowRollButton();
        }

        // One buyer's window: the panel until Continue; the choice is the contributions made in it.
        private IEnumerator ShowBuyPanelAndWaitContinue(PlayerSetupData buyer, MatchDecision purchases,
            Action<IReadOnlyList<ResourceType>> done)
        {
            IInitiativePurchase purchase = ShowBuyPanelFor(buyer);
            bool pressed = false;
            if (continueButton != null) ShowContinueButton(() => pressed = true);
            else pressed = true;
            while (!pressed && purchases.IsPending) yield return null;
            if (!pressed) yield break;
            if (continueButton != null) continueButton.gameObject.SetActive(false);
            buyPanel?.Lock();
            done(purchase != null ? purchase.SessionContributions : Array.Empty<ResourceType>());
        }

        // The world this popup was shown for is gone (online in-place apply, S12) or the match exits
        // (GameTurnController.HideTurnPresentation): no roll, no purchase, nothing of the old players kept.
        public void Hide()
        {
            StopAllCoroutines();
            _purchases?.Cancel();
            _purchases = null;
            _hotseatBuying = false;
            _remoteBuying = 0;
            _remotePurchase = false;
            _onResolved = null;
            _notify = null;
            _pendingOrder = null;
            _players = null;
            ShowBuyPanelFor(null);
            ClearRows();
            if (panelRoot != null && panelRoot.activeSelf)
            {
                panelRoot.SetActive(false);
                UIFocusUtility.SetModal(this, null);
            }
        }

        // The buyer just bought/refunded a die — resize their row's tokens slots to match so
        // Roll doesn't visually snap the count when it's actually pressed.
        private void OnBuyPanelTokenCountChanged()
        {
            PlayerSetupData human = _buyer;
            if (human != null && _rowByPlayer.TryGetValue(human, out TokenRowUI row))
                row.SetPlayer(human, TurnOrderResolver.TokenCountFor(human));
        }

        private void RollAll()
        {
            if (_hotseatBuying || _remoteBuying > 0 || _remotePurchase
                || (rollButton != null && !rollButton.gameObject.activeSelf))
                return;
            if (buyPanel != null)
                buyPanel.Lock();

            TurnOrderResolution resolution = TurnOrderResolver.Resolve(_players);
            _pendingOrder = resolution.Order;

            if (rollButton != null)
                rollButton.gameObject.SetActive(false);

            StartCoroutine(AnimateResolution(resolution));
        }

        private IEnumerator AnimateResolution(TurnOrderResolution resolution)
        {
            foreach (InitiativeRollRound round in resolution.Rounds)
            {
                int pending = 0;
                foreach (KeyValuePair<PlayerSetupData, TokenRollResult> entry in round.Rolls)
                    if (_rowByPlayer.TryGetValue(entry.Key, out TokenRowUI row))
                    {
                        pending++;
                        row.ShowRoll(entry.Value, () => pending--);
                    }
                yield return new WaitUntil(() => pending == 0);
            }

            for (int i = 0; i < resolution.Order.Count; i++)
                if (_rowByPlayer.TryGetValue(resolution.Order[i], out TokenRowUI row))
                    row.ShowRank(i + 1);

            if (continueButton != null)
                ShowContinueButton(() => Finish(resolution.Order));

            if (IsAutoRollEnabled)
                StartCoroutine(AutoContinueAfterDelay(resolution.Order));
        }

        // panelRoot's own activeSelf doubles as the "already finished" guard — a manual
        // Continue click and the auto-Continue coroutine (see AutoContinueAfterDelay) can both be
        // armed at once when the toggle is on, and continueButton itself is never deactivated on
        // Finish (only panelRoot is), so without this a click just before the delay expires
        // would let the coroutine fire Finish a second time and double-invoke _onResolved.
        private void Finish(List<PlayerSetupData> order)
        {
            if (panelRoot != null && !panelRoot.activeSelf)
                return;
            if (panelRoot != null)
                panelRoot.SetActive(false);
                UIFocusUtility.SetModal(this, null);
            _onResolved?.Invoke(order);
        }

        private void ClearRows()
        {
            UIUtility.DestroyAndClear(_rows);
            _rowByPlayer.Clear();
        }
    }
}
