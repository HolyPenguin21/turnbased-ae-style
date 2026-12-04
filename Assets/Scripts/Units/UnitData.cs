using System.Collections.Generic;
using System.Threading;
using Game.Cards;
using Game.Players;
using UnityEngine;

namespace Game.Units
{
    // A unit's core stats — pure data, no map presence of its own at all (only its ArmyData
    // does — see ArmyData.Controller). A unit is always exactly wherever its army is; there is
    // deliberately no per-unit Hex field to keep in sync with that.
    public partial class UnitData
    {
        private static int _nextRuntimeId;

        // Stable identity for this live card instance. Names and roster indexes are not identities:
        // two copies of the same card may share both over a turn, and a transfer can reorder them.
        // AI V2 freezes this value into a Refit proposal and re-resolves the exact unit immediately
        // before execution. It is intentionally runtime-only; UnitData itself is runtime state.
        public readonly int RuntimeId;
        public UnitData() : this(true) { }
        private UnitData(bool live, int projectionId = -1) => RuntimeId = live ? Interlocked.Increment(ref _nextRuntimeId) : projectionId;
        // Read-only AI projection, never published to the game registries.
        internal static UnitData CreateProjection(int identity = -1) => new UnitData(false, identity);
        // Tactical lookahead may consume equipment on this private copy. In particular the
        // ability sets are owned by the projection; neither live identity nor registries change.
        internal UnitData CloneForCombat()
        {
            var copy = CreateProjection(RuntimeId);
            copy.Name = Name; copy.Owner = Owner; copy.IsHero = IsHero; copy.IsSummoned = IsSummoned;
            copy.Attack = Attack; copy.Defense = Defense; copy.Range = Range; copy.Initiative = Initiative;
            copy.HitPointsMax = HitPointsMax; copy.HitPointsCurrent = HitPointsCurrent;
            copy.LuckMax = LuckMax; copy.LuckCurrent = LuckCurrent; copy.CommandRating = CommandRating;
            copy.ActivationApCost = ActivationApCost;
            copy._moveMax = _moveMax; copy._moveCurrent = _moveCurrent; copy._moveSpent = _moveSpent;
            copy.BerserkStacks = BerserkStacks; copy.BerserkDefenseLost = BerserkDefenseLost;
            copy.DrillAttackBonus = DrillAttackBonus; copy.IsAviation = IsAviation;
            copy.IsPrisoner = IsPrisoner; copy.IsHidden = IsHidden;
            copy.OriginatingCard = OriginatingCard; copy.CatalogSource = CatalogSource; copy.Equipment = Equipment; copy.Mutator = Mutator;
            copy.AttachmentBase = AttachmentBase; copy.AttachmentApplied = AttachmentApplied;
            copy.AttachmentResources = AttachmentResources; copy.CombatRecord = CombatRecord;
            copy.Abilities.UnionWith(Abilities); copy.TypeTags.UnionWith(TypeTags);
            return copy;
        }
        // Load path: a unit rebuilt under its saved identity; later units are numbered above it.
        internal static UnitData WithRuntimeId(int runtimeId)
        {
            ReserveIdentity(runtimeId);
            return new UnitData(false, runtimeId);
        }
        internal static UnitData CreateDetached(int runtimeId) => new UnitData(false, runtimeId);

        public string Name;
        public PlayerSetupData Owner;

        // Carried over from CardDefinition.grantedAbilities at spawn time (see
        // HexSelectionController.Factory.SpawnUnit) — the single source of a unit's special
        // abilities (see Game.Cards.UnitAbilities). ArmyUnitCardUI/ArmyViewerModalUI/CardUI
        // already display whatever's here via GameConfig.FormatAbilities.
        public readonly HashSet<string> Abilities = new HashSet<string>();
        public bool HasAbility(string ability) => Abilities.Contains(ability);

        // Individual stealth (see Game.Map.StealthSystem) — set/cleared ONLY through
        // StealthSystem.EnterStealth/ExitStealth so its detection table and change
        // notifications stay in sync. Owner-facing "this unit is in stealth"; whether a
        // given enemy currently sees it is a separate per-observer question
        // (StealthSystem.IsHiddenFrom). Only a unit carrying a StealthN ability
        // (AbilityParams.GetStealthLevel > 0) can ever be put into it.
        public bool IsHidden;
        // Stealth is toggled at most once per own turn (project owner, 2026-10-22 — a unit that
        // revealed itself cannot vanish again until its next turn). Set by
        // StealthSystem.TryEnterStealth and by every exit from stealth, cleared by GameTurnController.ReplenishMoveForOwner.
        public bool HasEnteredStealthThisTurn;

        // Carried over from CardDefinition.unitTypeTags at spawn time, same as Abilities —
        // classification (Bio/Mechanical/Armored/...), shown only in ArmyViewerModalUI's
        // detail panel (ShowUnitDetail), right after the unit's name. Only some tags affect
        // combat so far (see UnitAbilities.Hyperkinetic).
        public readonly HashSet<UnitTypeTag> TypeTags = new HashSet<UnitTypeTag>();

        // Independent permanent attachment references. Effective grants are baked into the
        // live fields by EquipmentSystem; each occupied slot rejects a second attachment.
        public CardDefinition Equipment;
        public CardDefinition Mutator;

        // Permanent attachment snapshots; current fields may also carry temporary runtime deltas.
        internal PredictedEquipmentState? AttachmentBase;
        internal PredictedEquipmentState? AttachmentApplied;
        internal AttachmentResourceState? AttachmentResources;

        // Battles survived, damage dealt/taken and kills over this body's whole match (see
        // UnitCombatRecord). Written only by the live combat paths; saved with the unit.
        public UnitCombatRecord CombatRecord;

        // How many times UnitAbilities.Berserk has triggered so far THIS battle — Attack/
        // Defense above already carry the +1/-1 per stack (see BattleAttackPopupUI.
        // ResolveDamage), this is only kept so BattleScreenUI.Combat.cs's FinishBattleEnd can
        // revert it once the battle's over (the manual's own "for the duration of the battle",
        // not a permanent buff — see UnitAbilities.Berserk).
        public int BerserkStacks;

        // Total Defense actually removed by Berserk stacks so far (<= BerserkStacks, since
        // ResolveDamage floors Defense at 1 and a stack triggered while already at that floor
        // removes nothing). FinishBattleEnd's revert adds this back rather than BerserkStacks
        // itself, so a unit that got floored mid-battle doesn't end up with MORE Defense than it
        // started with once the buff is reverted.
        public int BerserkDefenseLost;

        // Attack granted by an allied UnitAbilities.Drill carrier for the CURRENT combat round
        // only — already folded into Attack above. BattleEngine takes it back off at the next
        // round start and at battle end (RevertTemporaryBattleStats), same reasoning as Berserk.
        public int DrillAttackBonus;

        // Restored at the start of every turn. A move never spends more than what's left — an
        // army stops short of any hex it can't fully afford (see ArmyMovementOperation) —
        // so this never goes negative; only ever capped from above at Max.
        private int _moveMax;
        private int _moveCurrent;
        private int? _moveSpent;
        private UnitData _transportCarrier;
        private Game.Map.ArmyData _transportArmy;

        // Permanent card/attachment speed stays separate from the army's temporary support.
        public int PermanentMoveMax => _moveMax;
        internal UnitData AssignedTransportCarrier => _transportCarrier;
        internal Game.Map.ArmyData TransportArmy => _transportArmy;
        public UnitData TransportCarrier => _transportCarrier != null && _transportArmy != null
            && !_transportArmy.IsPrison && !_transportArmy.IsAirfield && !_transportArmy.IsAirArmy
            && HitPointsCurrent > 0 && !IsPrisoner && TypeTags.Contains(UnitTypeTag.Infantry)
            && _transportCarrier.HitPointsCurrent > 0 && !_transportCarrier.IsPrisoner
            && _transportCarrier.HasAbility(UnitAbilities.Transport)
            && _transportArmy.Members.Contains(this) && _transportArmy.Members.Contains(_transportCarrier)
            ? _transportCarrier : null;

        public int MoveMax
        {
            get => System.Math.Max(_moveMax, TransportCarrier?.PermanentMoveMax ?? 0);
            set => _moveMax = value;
        }
        public int MoveCurrent
        {
            get => _moveSpent.HasValue ? System.Math.Max(0, MoveMax - _moveSpent.Value) : _moveCurrent;
            set
            {
                if (!_moveSpent.HasValue) { _moveCurrent = value; return; }
                // A clamp to zero must not erase spending beyond the reduced native maximum.
                _moveSpent = value <= 0 ? System.Math.Max(_moveSpent.Value, MoveMax)
                    : System.Math.Max(0, MoveMax - value);
            }
        }
        internal int MovementSpent => _moveSpent ?? System.Math.Max(0, _moveMax - _moveCurrent);
        internal int CurrentMoveAtMaximum(int maximum) => System.Math.Max(0, maximum - MovementSpent);
        internal void RestoreMovementSpent(int spent)
        {
            _moveSpent = System.Math.Max(0, spent);
            _moveCurrent = System.Math.Max(0, _moveMax - _moveSpent.Value);
        }
        internal void SetTransportCarrier(UnitData carrier, Game.Map.ArmyData army)
        {
            if (_transportCarrier == carrier && _transportArmy == army) return;
            RestoreMovementSpent(MovementSpent);
            _transportCarrier = carrier;
            _transportArmy = carrier != null ? army : null;
        }

        // How much AP it costs to activate THIS unit's army for its first move order of the
        // turn — per-unit, not a shared constant, so heavier units (tanks, etc.) cost more to
        // activate than light infantry (see ArmyData.ActivationApCost, which takes the max
        // across an army's members). Carried over from CardDefinition.activationApCost at
        // spawn time (see HexSelectionController.SpawnUnit). The activation itself — whether
        // it's already been paid this turn — is tracked per-ARMY now (ArmyData.
        // HasActivatedThisTurn), not per-unit: a unit never moves on its own, only as part of
        // an army, so there's no such thing as "this one unit already activated" any more.
        public int ActivationApCost = 1;

        // Aviation state belongs to the actual card instance, rather than to its army: a mixed
        // plane/helicopter stack can therefore apply fuel and emergency movement to each member
        // independently before the army takes its slowest effective movement value.
        public bool IsAviation;
        public int LaunchEnergyCost;
        public int TurnsWithoutRefuel;
        public int AntiAirRadius = 1;
        // A ground Unit with positive capacity supplies a mobile airfield. These two containers
        // belong to this live card, so transfers between ground armies preserve the cargo.
        public int AirfieldCapacity;
        internal Game.Map.ArmyData CarrierAirfield;
        internal Game.Map.ArmyData CarrierFlightDeck;
        internal void RefreshCarrierContainerNames()
        {
            if (CarrierAirfield != null) CarrierAirfield.Name = "Carrier - Airfield";
            if (CarrierFlightDeck != null) CarrierFlightDeck.Name = "Carrier - Wing";
        }
        public int ConsecutiveUnlandedEnds;
        public bool HasEmergencyFlightPenalty;
        public bool HasAirAttackedThisTurn;
        // This aircraft's current sortie has already paid its launch (ActivationApCost +
        // LaunchEnergyCost). Lives on the card instance, not the army: it survives turn changes
        // and transfers between airborne stacks, so neither a new turn nor a new shell makes an
        // airborne aircraft pay again, and a stored aircraft joining a paid stack still owes its
        // own share. Cleared only by a completed landing (AviationRules.ResetAfterLanding).
        public bool SortieLaunchPaid;

        // The card this unit was originally deployed from, if any — carried over at spawn time
        // (see HexSelectionController.Factory.SpawnUnit) purely so a container that can lose its
        // contents without a battle (an airfield or air army emptied on capture/destruction, see
        // AviationActions.ReturnAircraftToDeck) can hand the card back to its owner instead
        // of just deleting it. Null for anything spawned without a definition on hand (neutral/
        // hex-event armies) — those are never returned anywhere on removal.
        public CardDefinition OriginatingCard;

        // The authored card this body's base stats were materialized from, including neutral,
        // hex-event and summoned bodies that have no returnable OriginatingCard. A loaded save
        // re-derives the authored part of the unit from this definition, so a balance patch
        // reaches units already on the map (project owner, 2026-11-04). Null for stand-ins not
        // built from a card (facility AA gunners, AI projections).
        public CardDefinition CatalogSource;

        // What this unit originally cost to play from hand — carried over from
        // CardDefinition.apCost/resourceCost at spawn time, same as ActivationApCost. Only
        // consumed by UnitRepair. RepairResourceCost is rolled once from this full card cost
        // when the unit enters play, then stays fixed for this exact card instance; a
        // neutral/hex-event spawn carries these too for consistency even though it's never
        // repairable (repair requires an owned Base or ground mechanic — see UnitRepair.CanRepairAt).
        public int ApCost;
        public ResourceCost OriginalResourceCost;
        public ResourceCost RepairResourceCost;

        // Whether this unit is a Hero card, and if so, how many army slots it unlocks (see
        // ArmyData.Capacity) — a hero-led army's capacity comes from this instead of the flat
        // no-hero default. Meaningless when IsHero is false. Carried over from
        // CardDefinition.commandRating at spawn time, same as MoveMax/ActivationApCost.
        public bool IsHero;

        // Whether this unit takes an action in a Ground Combat round. Heroes remain passive
        // command pieces in BattleTurnOrder, but they ARE valid targets while present on the
        // tactical grid; their base defense against a normal attack is LuckMax.
        public bool IsGroundCombatant => !IsHero;
        public int CommandRating;

        // Meaningful only for a hero (same as CommandRating) — spent during a battle challenge
        // to re-roll an unsuccessful die in the attacker's or defender's own pool (see the
        // manual's Ground-to-Ground Combat and BattleChallengeSession.TrySpend). Restored to
        // LuckMax when the ground encounter ends (BattleEngine.RefillArmyLuckAfterBattle ->
        // RefillLuckAfterBattle), not per strategic turn — same "current vs. max" split as
        // HitPointsCurrent/HitPointsMax.
        public int LuckCurrent;
        public int LuckMax;

        // The card art this unit was spawned from (see CardDefinition.art), carried over at
        // spawn time same as MoveMax/CommandRating — the map marker itself only ever shows the
        // owner's own faction army marker (see FactionCardCatalog.armyPrefab), but
        // ArmyViewerModalUI's card grid shows this real per-unit art instead.
        public Sprite Art;
        // Carried over from CardDefinition.detailArt at spawn time (falling back to Art itself
        // when the card never set one — see HexSelectionController.SpawnUnit) — the image
        // ArmyViewerModalUI/BattleScreenUI's own ShowUnitDetail shows in the detail panel,
        // deliberately separate from the compact card thumbnail above.
        public Sprite DetailArt;

        // Combat stats (see Game.Combat) — carried over from CardDefinition at spawn time, same
        // as everything else above. Range is how many rows ahead of this unit's own row it can
        // reach during Ground Combat (see the manual); a unit with Range 1 must be in the Front
        // row to attack at all.
        public int Attack;
        // The defender's own tokens-pool size in a Ground-to-Ground Challenge (see the manual) —
        // carried over from CardDefinition.defenseRating, named to avoid colliding with that
        // same class's unrelated BuildingData-facing `defense` field.
        public int Defense = 1;
        public int Range = 1;
        public int HitPointsMax = 1;
        public int HitPointsCurrent = 1;
        public BattleRow Row = BattleRow.Front;

        // Determines turn order within a battle round (see project_combat_design_decisions
        // memory — not yet consumed anywhere, battle resolution doesn't exist yet). A
        // non-hero unit's effective initiative is its own value here; a hero's is added as a
        // bonus on top of every unit in its army (see the manual's own base+bonus+hero luck
        // formula, simplified to a flat per-unit stat instead of an army-level sum).
        public int Initiative = 1;

        // Set when a Capture Kill Challenge captures this hero (see BattleScreenUI.Combat.cs's
        // TryImprison) — Owner has already been reassigned to the captor at that point (so
        // ArmyRegistry.AllForOwner/UI ownership tags all read correctly for a card sitting in
        // the captor's Prison army, see ArmyData.IsPrison), CapturedFrom remembers who it
        // belonged to before that, for whenever a "return prisoners" mechanic exists to read it
        // (not implemented yet — see the user's own note; no such mechanic exists in this
        // project today, only the data needed to support one later).
        public bool IsPrisoner;
        public PlayerSetupData CapturedFrom;

        // True only for a unit conjured into a single battle by UnitAbilities.RaiseTheRots (see
        // BattleScreenUI.Show). Such a unit is an ordinary combatant while that battle runs but
        // must NEVER reach the strategic map — BattleScreenUI.StripSummonedUnits removes every
        // IsSummoned member from its army as the battle tears down (and before a retreat
        // relocates the army), and a chained fight on the same hex conjures a fresh set.
        public bool IsSummoned;

        public void ReplenishMoveForNewTurn()
        {
            _moveSpent = 0;
            _moveCurrent = _moveMax;
            EquipmentSystem.ReconcileResourceRefill(this, EquipmentStat.MoveMax);
        }

        // Luck isn't a "gained per turn" resource like Move, and doesn't refill on the strategic
        // turn cycle at all — it just fully refills as soon as each battle actually ends (see
        // BattleScreenUI.Combat.cs's OnBattleOutcomeAcknowledged), same as a building's
        // StructurePoints don't heal but a hero's spent Luck does (per the manual).
        // The one write of a challenge's remaining Luck back to the hero (BattleEngine.ApplyRemainingLuck).
        public void SetRemainingLuck(int remaining) => LuckCurrent = Mathf.Clamp(remaining, 0, LuckMax);

        public void RefillLuckAfterBattle()
        {
            LuckCurrent = LuckMax;
            EquipmentSystem.ReconcileResourceRefill(this, EquipmentStat.Luck);
        }
    }
}
