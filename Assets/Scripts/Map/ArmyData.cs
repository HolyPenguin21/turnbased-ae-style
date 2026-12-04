using System.Collections.Generic;
using System.Linq;
using Game.Aviation;
using Game.Cards;
using Game.HexGrid;
using Game.Players;
using Game.Units;

namespace Game.Map
{
    // A container of units on one hex — same data/visual split as BuildingData (see Controller
    // below for the visual half). One player can have several armies on the same hex; only one
    // marker is ever visible per (hex, owner) at a time — see HexSelectionController.
    // RestackArmiesOn — even though every non-empty army still has its own ArmyController
    // underneath. IsGarrison marks the automatically created default one every citadel starts
    // with (see CitadelSetupController) — deployed Unit/Hero cards land in the garrison first
    // (see CardHandUI.TryPlayCard), same as the original game's manual describes it, rather than
    // needing a separate "unassigned pile" data structure of its own.
    public partial class ArmyData
    {
        // Stable identity across the army's whole lifetime, independent of Hex — a move only ever
        // updates Hex on this SAME instance (see ArmyRegistry.MoveArmy), never recreates the object,
        // so this Id is safe for another player's own memory of it to key on. Added 2026-08-23
        // (project owner's own call) so AiMapMemory can recognize "same physical army, new
        // position" and update its sighting of it in place instead of leaving a stale record
        // behind under the army's old hex — see AiMapMemory.EnemySightings' own comment for the
        // bug this fixes.
        private static int _nextId;
        public readonly int Id;
        public ArmyData() : this(assignIdentity: true) { }
        private ArmyData(bool assignIdentity) => Id = assignIdentity ? _nextId++ : -1;
        private ArmyData(int restoredId)
        {
            Id = restoredId;
            ReserveIdentity(restoredId);
        }
        // Load path: an army rebuilt under its saved identity; later armies are numbered above it.
        internal static ArmyData WithIdentity(int id) => new ArmyData(restoredId: id);
        internal static ArmyData CreateDetached(int id) => new ArmyData(false, id);
        private ArmyData(bool assignIdentity, int identity) => Id = assignIdentity ? _nextId++ : identity;

        // Brand-new game/session (see ArmyRegistry.Clear, run by MatchStateInventory.
        // ResetForNewMatch with every other registry wipe) — without this the id sequence just
        // kept climbing across sessions in the same process. Never compared across sessions
        // today, so purely cosmetic, but kept in sync with ArmyRegistry.Clear for the same reason
        // every other static registry gets a full wipe there.
        internal static void ResetIdentitySequence() => _nextId = 0;
        // A last-seen roster is display-only and never enters ArmyRegistry, so it must not burn
        // a live identity merely because a human observer refreshed the same sighting.
        internal static ArmyData CreateVisualSnapshot() => new ArmyData(assignIdentity: false);
        // Populated only on CreateVisualSnapshot instances so the read-only last-seen modal
        // never consults a building that may have changed later behind fog.
        internal void SetVisualActivation(bool activated)
        {
            if (Id != -1) throw new System.InvalidOperationException("Expected display-only army.");
            HasActivatedThisTurn = activated;
        }
        public int? VisualSnapshotDefenseBonus;
        public int? VisualSnapshotConstructionDefense;
        public int? VisualSnapshotCurrentMovement;
        public int? VisualSnapshotMaxMovement;
        public string Name;
        private HexCoord hex;
        private PlayerSetupData owner;
        public HexCoord Hex
        {
            get => hex;
            set { if (ArmyRegistry.IsRegistered(this)) ArmyRegistry.MoveArmy(this, value); else hex = value; }
        }
        public PlayerSetupData Owner
        {
            get => owner;
            set { if (ArmyRegistry.IsRegistered(this)) ArmyActions.ChangeOwner(this, value); else owner = value; }
        }
        internal void SetHex(HexCoord value) => hex = value;
        internal void SetOwner(PlayerSetupData value) => owner = value;
        public bool IsGarrison;
        // Marks the one Prison army every citadel starts with (see CitadelSetupController) —
        // holds Captured heroes (see BattleScreenUI.Combat.cs's TryImprison), immobile like the
        // garrison but additionally: never gets a map marker (see HexSelectionController.
        // NonEmptyArmiesAt), never appears on the hex-side "pick an army to move" row (see
        // HexSelectionController.RefreshArmyButtonRow), and its contents can't be dragged/moved
        // at all once shown (see ArmyViewerModalUI.IsReadOnly folding this in).
        public bool IsPrison;
        // An airfield is an immobile aircraft container created lazily at an owned Barracks hex.
        // An air army is the mobile counterpart.  Both remain ArmyData so the registry, FOW and
        // modal stack keep one source of truth instead of a parallel aviation collection.
        public bool IsAirfield;
        public bool IsAirArmy;
        public UnitData CarrierUnit;
        public bool IsCarrierContainer => CarrierUnit != null;
        public bool IsCarrierFlightDeck => CarrierUnit != null && !IsAirfield;
        // Retained after take-off, when the wing becomes independent of its carrier.
        public UnitData LaunchCarrier;
        public bool WasCarrierWing => LaunchCarrier != null;
        private readonly List<UnitData> members = new List<UnitData>();
        private MemberCollection memberCollection;
        private IReadOnlyList<UnitData> readOnlyRoster;
        public MemberCollection Members => memberCollection ??= new MemberCollection(this);
        public IReadOnlyList<UnitData> Roster => readOnlyRoster ??= members.AsReadOnly();

        // Detached planners and loaders can build a roster with the existing list helpers.
        // The same handle rejects edits as soon as its army is registered.
        public sealed class MemberCollection : IReadOnlyList<UnitData>
        {
            private readonly ArmyData army;
            internal MemberCollection(ArmyData army) => this.army = army;
            private List<UnitData> Items => army.members;
            private List<UnitData> Detached
            {
                get { army.RequireDetachedRoster(); return Items; }
            }

            public int Count => Items.Count;
            public UnitData this[int index]
            {
                get => Items[index];
                set => Detached[index] = value;
            }

            public List<UnitData>.Enumerator GetEnumerator() => Items.GetEnumerator();
            IEnumerator<UnitData> IEnumerable<UnitData>.GetEnumerator() => GetEnumerator();
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            public bool Contains(UnitData unit) => Items.Contains(unit);
            public int IndexOf(UnitData unit) => Items.IndexOf(unit);
            public bool Exists(System.Predicate<UnitData> predicate) => Items.Exists(predicate);
            public UnitData Find(System.Predicate<UnitData> predicate) => Items.Find(predicate);
            public List<UnitData> FindAll(System.Predicate<UnitData> predicate) => Items.FindAll(predicate);
            public UnitData[] ToArray() => Items.ToArray();
            public void Add(UnitData unit) => Detached.Add(unit);
            public void AddRange(IEnumerable<UnitData> units) => Detached.AddRange(units);
            public void Insert(int index, UnitData unit) => Detached.Insert(index, unit);
            public bool Remove(UnitData unit) => Detached.Remove(unit);
            public void RemoveAt(int index) => Detached.RemoveAt(index);
            public void RemoveRange(int index, int count) => Detached.RemoveRange(index, count);
            public void Clear() => Detached.Clear();
            public void Reverse() => Detached.Reverse();
        }

        private void RequireDetachedRoster()
        {
            if (ArmyRegistry.IsRegistered(this))
                throw new System.InvalidOperationException("Use army commands to change a registered roster.");
        }

        internal void AppendRosterMember(UnitData unit) => members.Add(unit);
        internal void RemoveRosterMember(UnitData unit) => members.Remove(unit);

        internal void ReplaceRoster(IEnumerable<UnitData> roster)
        {
            members.Clear();
            if (roster != null) members.AddRange(roster);
        }

        // The player's own last battle-grid layout for this specific army (see
        // BattleScreenUI's Arrangement phase) — keyed by unit reference so it survives members
        // being added/removed; a member missing from this map on the next battle just falls back
        // to auto-fill (same rule BattleGrid.FromArmies already uses), same as a brand new army
        // with no saved layout at all.
        public readonly Dictionary<UnitData, (int row, int col)> SavedArrangement = new Dictionary<UnitData, (int row, int col)>();

        // The map-level marker for this army (see ArmyController/HexSelectionController.
        // CreateArmyMarker) — created once, alongside the ArmyData itself, and kept for its
        // whole lifetime. A unit has no marker of its own any more; this is the only one.
        public ArmyController Controller;
        public ArmyMovementOperation Movement { get; internal set; }
        public bool IsMovementBusy => Movement?.IsBusy == true;

        // A unit never moves on its own any more — only its army does (see
        // HexSelectionController.TryIssueMoveOrder), and the garrison specifically can never
        // move at all (IsGarrison). Activation is tracked here instead of per-unit for the
        // same reason: "has this army already spent its first-move AP this turn" is a
        // per-army question now, not a per-unit one. Reset alongside every member's own
        // MoveCurrent at the start of a turn (see GameTurnController.ReplenishMoveForOwner).
        // Private setter — mutate only through MarkActivated/ResetActivationForNewTurn below,
        // which keep this flag and _activationCoveredUnits (the actual per-unit ledger) in sync.
        public bool HasActivatedThisTurn { get; private set; }

        // Which members' own ActivationApCost has already been paid FOR THIS ARMY this turn —
        // either in bulk, when the army itself first activated (MarkActivated covers every
        // current member at once), or individually, when a unit joined an already-activated
        // army and paid its own share on the way in (see ArmyActions.TransferMember/
        // TransferMembersAtomic/SwapMembers, all now via MarkUnitActivationPaid). Consulted by
        // RequiresActivationCharge so a unit that leaves this army and comes back later THE
        // SAME TURN is never charged its ActivationApCost twice — the original bug report
        // (project owner, 2026-09-12): cycling a hero A→B→A "collapsed" AP because the old code
        // only ever checked the coarse HasActivatedThisTurn flag on the destination, with no
        // memory of which specific units its lump activation payment already covered.
        private readonly HashSet<UnitData> _activationCoveredUnits = new HashSet<UnitData>();

        // Whether `unit` joining this army RIGHT NOW would need to pay its own ActivationApCost
        // again. False whenever the army hasn't activated yet this turn (its eventual first
        // move order will sweep `unit` into that lump payment for free, same as any other
        // current member — see MarkActivated) OR `unit` is already in the covered ledger above
        // (it — or this exact join — already paid for a spot in THIS army earlier this turn).
        public bool RequiresActivationCharge(UnitData unit)
            => HasActivatedThisTurn && !_activationCoveredUnits.Contains(unit);

        // Read-only projection boundary for AI snapshots. The authoritative ledger remains private;
        // Analysis only asks whether this exact live unit has already paid for this exact army.
        public bool HasActivationCoverageFor(UnitData unit)
            => unit != null && _activationCoveredUnits.Contains(unit);

        // Called once, the moment this army is actually given its first move order of the turn
        // (see HexSelectionController.Movement.TryIssueMoveOrder) — the lump ActivationApCost
        // payment made right then already covers every CURRENT member, so all of them become
        // ledger-covered together instead of each needing an individual charge later.
        public void MarkActivated()
        {
            HasActivatedThisTurn = true;
            foreach (UnitData member in Members)
                _activationCoveredUnits.Add(member);
        }

        // Records that `unit`'s own activation share has now been paid for THIS army — call
        // right after actually charging it for a fresh join into an already-activated army (see
        // ArmyActions.TransferMember and friends). Idempotent and safe to call unconditionally
        // on every successful join (a join into a not-yet-activated army just pre-marks a unit
        // MarkActivated would have covered anyway): once set, this unit can leave and return to
        // THIS SAME army as many times as the player likes for the rest of the turn without ever
        // being charged again.
        public void MarkUnitActivationPaid(UnitData unit, bool paid = true)
        {
            // An enclosing transaction may compensate a join without leaving false coverage.
            if (paid) _activationCoveredUnits.Add(unit);
            else _activationCoveredUnits.Remove(unit);
        }

        // Start of a fresh turn (see GameTurnController.ReplenishMoveForOwner) — both the flag
        // and the per-unit coverage ledger reset together; nothing paid last turn carries over.
        public void ResetActivationForNewTurn()
        {
            HasActivatedThisTurn = false;
            _activationCoveredUnits.Clear();
        }

        // Repeat-strike bookkeeping (2026-08-26 follow-up) — which hex, and whether it actually
        // landed a strike, the most recent AviationCombatPresenter.ResolveAirStrikeAtCurrentHex
        // call resolved for THIS army. Overwritten every time that resolves (whether or not it
        // actually attacked), so these only ever describe the last hex-entry resolved — read them
        // immediately after a move that might have struck, same "read once right after" pattern
        // HasActivatedThisTurn's own callers already follow (see AiAggressionPlanner.
        // TryContinueAirStrikeTask). Aviation only; a ground army never sets these.
        public HexCoord? LastAirStrikeHex;
        public bool LastAirStrikeAttacked;
        // One-shot mission-owned endpoint policy. AviationCombatPresenter consumes and clears it;
        // ordinary movement leaves it null and therefore retains Standard strike behaviour.
        public AirStrikePolicy? PendingAirStrikePolicy;
        // Set only by a complete physical landing; cleared whenever aircraft board this shell.
        public bool AirWingLanded { get; internal set; }

        // How much AP it costs to activate this army for its first move order of the turn —
        // the sum of every member's own ActivationApCost (a bigger army costs more to get
        // moving as a whole, not just as much as its single heaviest member).
        public int ActivationApCost => ComputeActivationApCost(Members);

        // The SAME game rule as ActivationApCost, expressed as a pure function of a (candidate)
        // roster rather than always reading this instance's own Members — exactly the shape
        // ComputeCapacity already has, and for the same reason: AI planning has to price the
        // roster an assembly WOULD produce (host members + every body about to be transferred in)
        // before actually committing to the transfers. Pricing the untouched host instead
        // systematically underprices an assembled force (AI-01: a raid funded 1 AP that really
        // cost 4 once three bodies had joined the host).
        public static int ComputeActivationApCost(IEnumerable<UnitData> members)
        {
            if (members == null) return 0;
            int total = 0;
            foreach (UnitData member in members)
                if (member != null) total += member.ActivationApCost;
            return total;
        }

        // What THIS army would really be charged for its first move order of the turn if its
        // roster were `projectedMembers`. Activation semantics for an already-activated host are
        // unchanged: the lump payment was already made, so its first-move charge stays zero and a
        // transfer's own per-unit activation share (see RequiresActivationCharge) is a separate
        // cost this deliberately does not fold in.
        public int ProjectedActivationApCost(IEnumerable<UnitData> projectedMembers)
            => HasActivatedThisTurn ? 0 : ComputeActivationApCost(projectedMembers);

        // Energy is part of activation only for a real airborne stack. Keeping it on ArmyData
        // makes the move preview, move order and future AI use the same amount.
        public int ActivationEnergyCost => AviationRules.IsAirArmy(this)
            ? Members.Sum(m => m.LaunchEnergyCost)
            : 0;

        // THE cost of this army's next action (a move order or a stationary air strike) — read
        // by the route arrow, the order check, the real debit (ArmyActions.TryPayActivation) and
        // AI planning alike. A ground army pays its activation once per turn. An air army pays its
        // launch once per sortie: only members whose SortieLaunchPaid is not yet set are charged,
        // so continuing a paid sortie — this turn or any later one — costs 0 AP / 0 Energy.
        public int PendingActivationApCost => AviationRules.IsAirArmy(this)
            ? Members.Where(m => !m.SortieLaunchPaid).Sum(m => m.ActivationApCost)
            : HasActivatedThisTurn ? 0 : ActivationApCost;

        public int PendingActivationEnergyCost => AviationRules.IsAirArmy(this)
            ? Members.Where(m => !m.SortieLaunchPaid).Sum(m => m.LaunchEnergyCost)
            : 0;

        // Whether this army's next action still has something to pay (see above).
        public bool RequiresActivationPayment => AviationRules.IsAirArmy(this)
            ? Members.Any(m => !m.SortieLaunchPaid)
            : !HasActivatedThisTurn;

        // Shared movement — every member advances in lockstep, capped by whichever one has the
        // least left (see ArmyMovementOperation); Max is the same rule applied to MoveMax,
        // i.e. the army's per-turn movement budget before anything's been spent. Both 0 for an
        // empty army rather than throwing on Members[0].
        public int CurrentMovement => VisualSnapshotCurrentMovement ?? ComputeCurrentMovement(Members);
        // The fuel penalty reduces this turn's remaining MP only. Keep the printed maximum
        // unmodified so UI correctly reads, for example, 5/10 rather than 5/5.
        public int MaxMovement => VisualSnapshotMaxMovement ?? ComputeMaxMovement(Members);

        // Same slowest-member rule as the two properties above, as a pure function of a candidate
        // roster — a planner that projects a transfer has to know that recruiting a slower body
        // lowers the WHOLE army's movement before it promises a first step (AI-01).
        public static int ComputeCurrentMovement(IReadOnlyList<UnitData> members)
        {
            if (members == null || members.Count == 0) return 0;
            Dictionary<UnitData, UnitData> transports = ProjectTransport(members);
            int min = int.MaxValue;
            foreach (UnitData member in members)
                if (member != null)
                {
                    int maximum = ProjectedMemberMoveMax(member, transports);
                    int current = maximum == member.MoveMax ? member.MoveCurrent : member.CurrentMoveAtMaximum(maximum);
                    if (member.HasEmergencyFlightPenalty) current /= 2;
                    min = System.Math.Min(min, current);
                }
            return min == int.MaxValue ? 0 : min;
        }

        public static int ComputeMaxMovement(IReadOnlyList<UnitData> members)
        {
            if (members == null || members.Count == 0) return 0;
            Dictionary<UnitData, UnitData> transports = ProjectTransport(members);
            int min = int.MaxValue;
            foreach (UnitData member in members)
                if (member != null) min = System.Math.Min(min, ProjectedMemberMoveMax(member, transports));
            return min == int.MaxValue ? 0 : min;
        }

        // Canon capacity rule, computed fresh (never cached) so it's always correct as members
        // come and go: no hero -> 2; garrison without a hero -> a higher default since it's
        // meant to catch everything fresh off a card before it's sorted; a hero present ->
        // that hero's own CommandRating overrides both. Hard cap — no overflow-with-penalty
        // like the original (see project_armageddon_army_mechanic memory: user explicitly
        // dropped the soft-cap penalty). This is the nominal/target number — governs whether
        // something new may be ADDED (HasRoom, GarrisonReorgTask.FindGarrisonOverflow's
        // "shrink back toward this size" target) — NOT how many of the current Members are
        // shown; see EffectiveCapacity for that.
        private const int BaseCapacity = 2;
        private const int GarrisonBaseCapacity = 4;

        public int Capacity => ComputeCapacity(Members, IsGarrison);

        // THE army's commander: its first hero (heroes are kept as a contiguous prefix, see
        // TryReorderCommander). It alone gives the army its capacity (ComputeCapacity), its battle
        // Luck and its initiative bonus (BattleTurnOrder). Every "which hero leads this army"
        // question in battle, UI and AI reads this one rule. Null when the army has no hero.
        public UnitData Commander => CommanderOf(Members);

        public static UnitData CommanderOf(IEnumerable<UnitData> members)
        {
            if (members != null)
                foreach (UnitData member in members)
                    if (member != null && member.IsHero)
                        return member;
            return null;
        }

        // The Capacity rule as a pure function of a (candidate) member list, rather than always
        // reading this instance's own Members — lets a caller ask "what would capacity become
        // if the roster looked like THIS" before actually committing to an order.
        public static int ComputeCapacity(IEnumerable<UnitData> members, bool isGarrison) =>
            ComputeCapacity(members, isGarrison, m => m != null && m.IsHero, m => m.CommandRating);

        // The same rule over any member model (a planner's projection of a roster): the first hero
        // in list order commands.
        public static int ComputeCapacity<T>(IEnumerable<T> members, bool isGarrison,
            System.Func<T, bool> isHero, System.Func<T, int> commandRating)
        {
            int nominalCapacity = isGarrison ? GarrisonBaseCapacity : BaseCapacity;
            bool found = false;
            T commander = default;
            if (members != null)
                foreach (T member in members)
                    if (isHero(member)) { commander = member; found = true; break; }
            return ComputeProjectedCapacity(nominalCapacity, hasExistingHero: false,
                addedHeroCount: found ? 1 : 0,
                firstAddedHeroCommandRating: found ? commandRating(commander) : 0);
        }

        // Canonical capacity projection for BOTH live gameplay and read-only planning. A capacity
        // already governed by an existing commander stays as-is; otherwise the first added Hero
        // replaces the nominal field/garrison capacity with its CommandRating verbatim, including
        // zero. All deployment/planning callers must use this domain rule rather than restating it.
        public static int ComputeProjectedCapacity(int nominalCapacity, bool hasExistingHero,
            int addedHeroCount, int firstAddedHeroCommandRating)
        {
            if (hasExistingHero || addedHeroCount <= 0)
                return nominalCapacity;
            return firstAddedHeroCommandRating;
        }

        public static int ComputeProjectedCapacity(int nominalCapacity, bool hasExistingHero,
            CardDefinition incoming)
        {
            bool incomingHero = incoming != null && incoming.cardType == CardType.Hero;
            return ComputeProjectedCapacity(nominalCapacity, hasExistingHero,
                incomingHero ? 1 : 0, incomingHero ? incoming.commandRating : 0);
        }

        public static bool ProjectedRosterFits(int nominalCapacity, bool hasExistingHero,
            int projectedMemberCount, int addedHeroCount, int firstAddedHeroCommandRating)
            => projectedMemberCount <= ComputeProjectedCapacity(
                nominalCapacity, hasExistingHero, addedHeroCount, firstAddedHeroCommandRating);

        public static bool ProjectedRosterFits(int nominalCapacity, bool hasExistingHero,
            int projectedMemberCount, CardDefinition incoming)
            => projectedMemberCount <= ComputeProjectedCapacity(
                nominalCapacity, hasExistingHero, incoming);

        // Garrison-aware: the incoming card is judged on the roster the add would actually produce
        // (ProjectAdd), so a hero that outranks the current commander and thereby widens a full
        // garrison is admitted, exactly as AddMemberSorted will then arrange it.
        // Garrison capacity projection from facts, for planners that hold counts not rosters. A
        // normalized garrison is led by its highest-CommandRating hero (see NormalizeRoster), so
        // the governing value is the maximum over existing AND added heroes; with no hero at all
        // the nominal garrison capacity applies. Mirrors ComputeCapacity(NormalizeRoster(..)).
        public static int ComputeProjectedGarrisonCapacity(int nominalCapacity, int existingHeroCount,
            int existingMaxCommandRating, int addedHeroCount, int addedMaxCommandRating)
        {
            bool hasExisting = existingHeroCount > 0;
            bool hasAdded = addedHeroCount > 0;
            if (!hasExisting && !hasAdded) return nominalCapacity;
            if (hasExisting && hasAdded) return System.Math.Max(existingMaxCommandRating, addedMaxCommandRating);
            return hasExisting ? existingMaxCommandRating : addedMaxCommandRating;
        }

        public bool CanFitAdditionalCard(CardDefinition incoming) => CanFitAdditionalCard(incoming, null, null);

        public bool CanFitAdditionalCard(CardDefinition incoming, CardDefinition equipment, CardDefinition mutator)
        {
            if (incoming == null) return false;
            bool hero = incoming.cardType == CardType.Hero;
            var prospective = UnitData.CreateProjection();
            prospective.IsHero = hero;
            prospective.CommandRating = hero ? EquipmentSystem.Project(incoming, equipment, mutator).Stats[EquipmentStat.CommandRating] : 0;
            return RosterFits(ProjectAdd(Members, prospective, IsGarrison), IsGarrison);
        }

        // The cap only ever bites when something is about to be ADDED (see Capacity's own
        // comment) — an already-formed roster must never shrink or go partly invisible because
        // of it. Covers both a hand-authored map army built straight past the normal cap (see
        // CitadelSetupController.SpawnNeutralArmy) and a hero dying in battle leaving more
        // survivors than the no-hero baseline alone would show — the user's own call. Anything
        // that renders "how many slots does this army have" (ArmyViewerModalUI's grid/label)
        // should read this, not the raw Capacity.
        public int EffectiveCapacity => System.Math.Max(Capacity, Members.Count);

        public bool HasRoom => Members.Count < Capacity;

        // Whether `unit` can leave this army without stranding its own remaining roster over
        // capacity — the exact guard ArmyActions.TransferMember enforces before actually
        // committing a move (see that method's own "without room for everyone else" failReason),
        // exposed here so candidate-generation code can check BEFORE proposing a transfer that's
        // guaranteed to fail. Matters most for the Garrison: a hero standing in it can be the
        // only thing keeping an otherwise-over-stuffed roster legal (see ComputeCapacity — pull
        // that hero out and capacity falls back to GarrisonBaseCapacity), so recruiting them into
        // a field army can silently violate the very capacity rule TransferMember polices.
        public bool CanLeaveWithoutOvercrowding(UnitData unit)
        {
            // Airfield capacity comes from its building, not the ordinary army/hero rule; an
            // aircraft may always leave its storage container for a compatible air army.
            if (IsAirfield || IsCarrierFlightDeck)
                return Members.Contains(unit);
            var remaining = new List<UnitData>(Members);
            remaining.Remove(unit);
            return RosterFits(remaining, IsGarrison);
        }

        // HasRecce was removed when Recce became parameterized (r1s0/r1s4/...) — read
        // Game.Cards.AbilityParams.ArmyHasAnyRecce(army) / GetBestRecceRadius(army) instead.

        // Heroes always sit at the front of the roster (ArmyViewerModalUI's grid keeps them
        // there even as the player freely drags cards to reorder — see its hero-first reorder
        // clamp). A field army's new hero goes in right after whichever heroes are already there
        // and a regular unit at the very end. A GARRISON is additionally kept in canonical order
        // (NormalizeRoster): heroes by descending CommandRating, so the first hero — the one that
        // gives the garrison its Capacity and Commander — is always its best. A manual reorder in
        // the viewer therefore lasts until the next roster change.
        public void AddMemberSorted(UnitData unit)
        {
            RequireDetachedRoster();
            InsertRosterMemberSorted(unit);
        }

        internal void InsertRosterMemberSorted(UnitData unit)
        {
            if (IsGarrison)
            {
                members.Add(unit);
                NormalizeGarrisonOrder();
                return;
            }
            members.Insert(SortedInsertIndex(Members, unit.IsHero, m => m.IsHero), unit);
        }

        // Where AddMemberSorted puts a newcomer in a FIELD army: a hero right after the heroes
        // already there, any other unit at the end. Over any member model.
        public static int SortedInsertIndex<T>(IEnumerable<T> roster, bool incomingIsHero, System.Func<T, bool> isHero) =>
            incomingIsHero ? roster.Count(isHero) : roster.Count();

        // Canonical garrison order: heroes first, stable by descending CommandRating, an equal
        // rating led by the higher Luck (2026-11-25, owner: the commander's Luck is the battle's;
        // a full tie keeps the relative order), then ordinary units in their existing order. A
        // pure function of the list — never touches live Members.
        public static List<UnitData> NormalizeRoster(IEnumerable<UnitData> members) =>
            NormalizeRoster(members, m => m != null && m.IsHero, h => h.CommandRating, h => h.LuckCurrent);

        // The same order over any member model (a planner's projection of a roster).
        public static List<T> NormalizeRoster<T>(IEnumerable<T> members, System.Func<T, bool> isHero,
            System.Func<T, int> commandRating, System.Func<T, int> luck)
        {
            var heroes = new List<T>();
            var rest = new List<T>();
            if (members != null)
                foreach (T m in members)
                    (isHero(m) ? heroes : rest).Add(m);
            var ordered = heroes.OrderByDescending(commandRating).ThenByDescending(luck).ToList();
            ordered.AddRange(rest);
            return ordered;
        }

        // The roster `roster` + `unit` would have after AddMemberSorted into a container of the
        // given kind — the preview twin of the commit, so legality and result cannot diverge.
        public static List<UnitData> ProjectAdd(IEnumerable<UnitData> roster, UnitData unit, bool isGarrison)
        {
            var list = new List<UnitData>(roster ?? System.Array.Empty<UnitData>());
            if (isGarrison)
            {
                list.Add(unit);
                return NormalizeRoster(list);
            }
            list.Insert(SortedInsertIndex(list, unit != null && unit.IsHero, m => m != null && m.IsHero), unit);
            return list;
        }

        // Whether a FINAL roster is legal for its container kind: capacity is read from the order
        // the commit will establish (normalized for a garrison), not from a stale list order.
        public static bool RosterFits(IReadOnlyCollection<UnitData> finalRoster, bool isGarrison)
            => ComputeRosterCapacity(finalRoster, isGarrison) >= finalRoster.Count;

        // Capacity of a FINAL roster as the container will arrange it (a garrison is normalized
        // first). For a field army this is exactly ComputeCapacity.
        public static int ComputeRosterCapacity(IEnumerable<UnitData> finalRoster, bool isGarrison)
            => ComputeCapacity(isGarrison ? NormalizeRoster(finalRoster) : finalRoster, isGarrison);

        // Re-applies the canonical order to this garrison. True only if the order actually
        // changed (a no-op returns false and leaves Members untouched). Not a garrison -> false.
        public bool NormalizeGarrisonOrder()
        {
            if (!IsGarrison) return false;
            List<UnitData> ordered = NormalizeRoster(Members);
            bool same = true;
            for (int i = 0; i < ordered.Count && same; i++)
                same = ReferenceEquals(ordered[i], Members[i]);
            if (same) return false;
            ReplaceRoster(ordered);
            return true;
        }

        // Canonical zero-AP roster-order operation: make `hero` the FIRST member, so
        // ComputeCapacity reads ITS CommandRating (see that method — first hero wins). Pure
        // reorder — membership, unit identities and count are unchanged, nothing is spent, and
        // the very next Capacity read reflects the new order. Heroes stay a contiguous prefix
        // because `hero` is itself a hero moving to the front. Rejects a non-hero, a unit not in
        // this army, or a hero that is already first (no-op).
        public bool TryReorderCommander(UnitData hero, out string fail)
        {
            fail = null;
            if (hero == null || !hero.IsHero) { fail = "not a hero"; return false; }
            int idx = Members.IndexOf(hero);
            if (idx < 0) { fail = "hero not in this army"; return false; }
            if (idx == 0) { fail = "hero is already the commander"; return false; }
            var projected = Members.ToList(); projected.RemoveAt(idx); projected.Insert(0, hero);
            if (Id < 0)
            {
                if (!RosterFits(projected, IsGarrison)) { fail = "not enough capacity"; return false; }
                Members.Clear(); Members.AddRange(IsGarrison ? NormalizeRoster(projected) : projected); return true;
            }
            return ArmyActions.ReorderMembers(this, projected, out fail);
        }
    }
}
