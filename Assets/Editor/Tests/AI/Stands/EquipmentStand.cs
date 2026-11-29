#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Game.Ai;
using Game.Ai.V2;
using Game.Cards;
using Game.Combat;
using Game.Economy;
using Game.HexGrid;
using Game.Map;
using Game.Players;
using Game.Units;
using NUnit.Framework;
using UnityEditor;

namespace Game.EditorTests
{
    // ===========================================================================================
    //  EQUIPMENT STAND (owner request 2026-11-29): what the AI wants to make in its Laboratory /
    //  Factory and attach to its units, read against the enemy units it knows. A report, no
    //  expectations.
    //
    //  The world is the turn stand's (TurnStandCase: map, players, Citadels, context with the real
    //  Research/Production catalog, the AI hand); this stand places on it, from two authored AI
    //  decks picked at random (the enemy of another faction):
    //    * the own Citadel with a Laboratory and a Factory (the deck's facility cards, else the
    //      faction's) and an operator hero for each (the deck's, else the faction's), in the garrison;
    //    * random own units: garrison bodies, a field army (hero + bodies), unit cards in the hand;
    //    * the enemy Citadel with a garrison and an enemy field army (hero + bodies), all seen now.
    //  Three scenarios (where the enemy field army stands and what the own field army does):
    //    Calm       - the enemy far away, no task: the world composition prices everything;
    //    BaseThreat - the enemy two hexes from the own Citadel: the garrison is priced against it;
    //    Attack     - the own field army attacks the enemy Citadel: it is priced against the residents.
    //  Four resource sets (from the costs of the faction's offered cards): Rich (any card), Poor (the
    //  cheapest card only), Skewed (one resource 0, the rest rich), Random (0..the highest cost).
    //  The units are the same in all twelve runs of one report; only the resources' Random differs.
    //  The investment window is opened by the stand (the report also shows the game's own window for
    //  these resources), so the resources decide affordability only.
    //
    //  Per run the report shows both sides, then every own recipient (host) with what the game read
    //  for it and decided: its purpose, its own army as the valuation reads it, the enemy units it is
    //  dressed against (EquipmentUpgradeValuation.RecipientContextForTest, the functions
    //  ScoreEquipmentDelta calls), every verdict DevelopmentOpportunityEvaluator.Enumerate took for it
    //  (RecipientTraceForTest, inside the real pricing loop) and what was chosen; then Enumerate's
    //  ranking and its Development log lines. Every decision is the game's code: the stand only
    //  places the world, sets the resources and opens the investment window.
    //  Run by hand (Explicit). Output: Logs/EquipmentStand/EquipmentStand_<seed>.txt and the test log.
    //  EQUIPMENT_STAND_SEED repeats a report; EQUIPMENT_STAND_OWN / EQUIPMENT_STAND_ENEMY fix a deck.
    //  Unity-only (catalog assets, scene objects).
    // ===========================================================================================
    internal enum EquipmentScenario { Calm, BaseThreat, Attack }

    internal enum EquipmentResources { Rich, Poor, Skewed, Random }

    public sealed class EquipmentStandTests
    {
        private const string Legend = @"how to read a run:
  resources / window   the stock, and the investment window as the game would see it vs the stand's (open)
  -- own / -- enemy    both sides; eta = turns the enemy army needs to the own Citadel
  -- hosts             every own recipient (army members, then unit cards in hand):
      purpose          required (a task, a near-threatened base, an operator duty) or in-advance
      own army         the members the valuation reads besides the host, and what it reads of them
      dressed against  the enemy units it is priced against (its task's fight, or the world composition)
      + gain           an accepted verdict of a READY output (game units: combat + tactical)
      no gain / covers / does not fit / not priced   the other verdicts of the same pass
      CHOSEN           its place in the AI's final ranking (value = the task score, another scale)
  -- AI choice         DevelopmentOpportunityEvaluator.Enumerate, best first, and its [Dev] log lines";

        [Test, Explicit("report stand, run by hand")]
        public void Report()
        {
            string seedText = Environment.GetEnvironmentVariable("EQUIPMENT_STAND_SEED");
            int seed = int.TryParse(seedText, out int fixedSeed) ? fixedSeed : Environment.TickCount & int.MaxValue;
            var rng = new Random(seed);
            StartingDeckCatalog catalog = AssetDatabase.LoadAssetAtPath<StartingDeckCatalog>(TurnStandCase.CatalogPath);
            (StartingDeck own, StartingDeck enemy) = EquipmentStand.PickDecks(catalog, rng);
            int unitSeed = rng.Next();

            var report = new StringBuilder();
            report.AppendLine($"EQUIPMENT STAND seed={seed} own=\"{own.deckName}\" ({own.faction}) "
                + $"enemy=\"{enemy.deckName}\" ({enemy.faction})");
            report.AppendLine($"repeat: EQUIPMENT_STAND_SEED={seed}");
            report.AppendLine(Legend);
            var errors = new List<string>();
            bool first = true;
            foreach (EquipmentScenario scenario in Enum.GetValues(typeof(EquipmentScenario)))
                foreach (EquipmentResources resources in Enum.GetValues(typeof(EquipmentResources)))
                {
                    int resourceSeed = rng.Next();
                    report.AppendLine();
                    report.AppendLine($"######## {scenario} / {resources}");
                    try
                    {
                        report.Append(EquipmentStand.Run(own.deckName, enemy.deckName, scenario, resources,
                            unitSeed, resourceSeed, listCatalog: first));
                        first = false;
                    }
                    catch (Exception e)
                    {
                        report.AppendLine("ERROR " + e);
                        errors.Add($"{scenario}/{resources}: {e.GetType().Name}: {e.Message}");
                    }
                }

            string dir = Path.Combine(Directory.GetCurrentDirectory(), "Logs", "EquipmentStand");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"EquipmentStand_{seed}.txt");
            File.WriteAllText(path, report.ToString());
            TestContext.WriteLine("report: " + path);
            TestContext.WriteLine(report.ToString());
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
        }
    }

    // One run: the placement (TurnStandCase's stage) and the report of the staged world.
    internal sealed class EquipmentStand
    {
        private const int StandTurn = 6;
        private static readonly HexCoord Citadel = new HexCoord(0, 0);
        private static readonly HexCoord FoeCitadel = new HexCoord(6, 0);
        private static readonly HexCoord FieldHex = new HexCoord(2, 0);
        private static readonly HexCoord ThreatHex = new HexCoord(-2, 0);
        private static readonly HexCoord FarHex = new HexCoord(-7, 7);

        private readonly EquipmentScenario _scenario;
        private readonly EquipmentResources _resources;
        private readonly Random _units, _resourceRng;
        private readonly List<string> _notes = new List<string>();
        private readonly List<ArmyData> _enemies = new List<ArmyData>();
        private List<CardDefinition> _offered = new List<CardDefinition>();
        private ArmyData _garrison, _field;
        private bool _listCatalog;

        private EquipmentStand(EquipmentScenario scenario, EquipmentResources resources, int unitSeed, int resourceSeed)
        {
            _scenario = scenario; _resources = resources;
            _units = new Random(unitSeed); _resourceRng = new Random(resourceSeed);
        }

        internal static (StartingDeck Own, StartingDeck Enemy) PickDecks(StartingDeckCatalog catalog, Random rng)
        {
            List<StartingDeck> decks = catalog.aiDecks.Where(d => d != null && d.cards != null)
                .OrderBy(d => d.deckName, StringComparer.Ordinal).ToList();
            StartingDeck Named(string variable)
            {
                string name = Environment.GetEnvironmentVariable(variable);
                if (string.IsNullOrEmpty(name)) return null;
                return decks.FirstOrDefault(d => d.deckName == name)
                    ?? throw new InvalidOperationException($"{variable}: no AI deck \"{name}\"");
            }
            StartingDeck own = Named("EQUIPMENT_STAND_OWN") ?? decks[rng.Next(decks.Count)];
            List<StartingDeck> foes = decks.Where(d => d.faction != own.faction).ToList();
            StartingDeck enemy = Named("EQUIPMENT_STAND_ENEMY") ?? foes[rng.Next(foes.Count)];
            return (own, enemy);
        }

        internal static string Run(string ownDeck, string enemyDeck, EquipmentScenario scenario,
            EquipmentResources resources, int unitSeed, int resourceSeed, bool listCatalog)
        {
            var run = new EquipmentStand(scenario, resources, unitSeed, resourceSeed) { _listCatalog = listCatalog };
            using var stand = new TurnStandCase(ownDeck, enemyDeck, run.Place);
            if (!stand.Build())
                return "skipped: " + stand.Ignored + "\n";
            return run.Report(stand);
        }

        // ---- placement ------------------------------------------------------------------------
        private T Pick<T>(IReadOnlyList<T> items) => items[_units.Next(items.Count)];

        private bool Skip(TurnStandCase c, string why)
        {
            c.Ignored = why;
            return false;
        }

        private bool Place(TurnStandCase c, FamilyKit k)
        {
            StartingDeckCatalog catalog = k.Catalog;
            PlayerSetupData me = c.Me, foe = c.Foe;
            // The match's deck assignment: the authored deck's blueprints decide what an AI may make.
            Game.Core.GameSession.AssignAiDecks(new List<PlayerSetupData> { me, foe }, catalog);
            c.Ctx.TurnNumber = StandTurn;
            c.Hand.SetCurrentTurn(StandTurn);
            DevelopmentOpportunityEvaluator.ClearRecipientEvaluationCache();

            List<CardDefinition> ownCards = TurnStandCase.Cards(catalog,
                catalog.aiDecks.First(d => d != null && d.deckName == c.OwnDeck));
            List<CardDefinition> foeCards = TurnStandCase.Cards(catalog,
                catalog.aiDecks.First(d => d != null && d.deckName == c.EnemyDeck));
            FactionCardCatalog faction = catalog.GetCatalog(me.Faction);
            if (k.Bodies.Count == 0) return Skip(c, "own deck: no ground body");
            if (k.FoeBodies.Count == 0) return Skip(c, "enemy deck: no ground body");

            // The Laboratory / Factory and their operators.
            var operators = new List<CardDefinition>();
            foreach (ResearchProductionMode mode in AiArmyRoles.DevelopmentModes)
            {
                string ability = ResearchProductionSystem.FacilityAbility(mode);
                bool Founds(CardDefinition d) => ResearchProductionSystem.IsResearchProductionFacility(d)
                    && d.grantedAbilities.Contains(ability);
                CardDefinition facility = ownCards.FirstOrDefault(Founds);
                string source = "deck";
                if (facility == null)
                {
                    facility = faction?.ForType(CardType.Facility).FirstOrDefault(Founds);
                    source = "faction catalog";
                }
                if (facility == null)
                {
                    _notes.Add($"{mode}: no facility card in the deck or the faction catalog");
                    continue;
                }
                InfrastructureBuildOutcome placed = InfrastructureActions.TryPlaceFacility(facility, Citadel, me, 0, null);
                _notes.Add(placed.Ok ? $"{mode}: facility {facility.displayName} ({source})"
                    : $"{mode}: facility {facility.displayName} refused: {placed.FailReason}");

                string role = ResearchProductionSystem.RoleAbility(mode);
                bool Operates(CardDefinition d) => d.cardType == CardType.Hero
                    && UnitData.FromDefinition(d, me).HasAbility(role);
                if (operators.Any(Operates))
                {
                    _notes.Add($"{mode}: operator {operators.First(Operates).displayName} (already placed)");
                    continue;
                }
                CardDefinition hero = ownCards.FirstOrDefault(Operates);
                source = "deck";
                if (hero == null)
                {
                    hero = faction?.ForType(CardType.Hero).FirstOrDefault(Operates);
                    source = "faction catalog";
                }
                if (hero == null)
                {
                    _notes.Add($"{mode}: no {role} hero in the deck or the faction catalog");
                    continue;
                }
                operators.Add(hero);
                _notes.Add($"{mode}: operator {hero.displayName} ({source})");
            }

            // Own units, random from the deck.
            var garrison = new List<CardDefinition>(operators);
            int garrisonBodies = 1 + _units.Next(2);
            for (int i = 0; i < garrisonBodies; i++) garrison.Add(Pick(k.Bodies));
            _garrison = c.Army(me, Citadel, true, garrison.ToArray());

            var field = new List<CardDefinition>();
            List<CardDefinition> fieldHeroes = ownCards.Where(d => d.cardType == CardType.Hero
                && !operators.Contains(d)).ToList();
            if (fieldHeroes.Count > 0) field.Add(Pick(fieldHeroes));
            int fieldBodies = 2 + _units.Next(2);
            for (int i = 0; i < fieldBodies; i++) field.Add(Pick(k.Bodies));
            _field = c.Army(me, FieldHex, false, field.ToArray());

            List<CardDefinition> handable = ownCards.Where(d => d.cardType == CardType.Unit
                || d.cardType == CardType.Hero).ToList();
            foreach (CardData drawn in c.Hand.Hand.ToList())
                c.Hand.RemoveCard(drawn);
            int handCards = 3 + _units.Next(3);
            for (int i = 0; i < handCards && handable.Count > 0 && c.Hand.HasFreeSlot; i++)
                c.Hand.AddCard(new CardData(Pick(handable)));

            // Enemy units, random from the enemy deck: the Citadel's garrison and a field army.
            List<CardDefinition> foeHeroes = foeCards.Where(d => d.cardType == CardType.Hero).ToList();
            var foeGarrison = new List<CardDefinition>();
            int foeGarrisonBodies = 2 + _units.Next(2);
            for (int i = 0; i < foeGarrisonBodies; i++) foeGarrison.Add(Pick(k.FoeBodies));
            _enemies.Add(c.Army(foe, FoeCitadel, true, foeGarrison.ToArray()));
            var foeField = new List<CardDefinition>();
            if (foeHeroes.Count > 0) foeField.Add(Pick(foeHeroes));
            int foeFieldBodies = 3 + _units.Next(2);
            for (int i = 0; i < foeFieldBodies; i++) foeField.Add(Pick(k.FoeBodies));
            _enemies.Add(c.Army(foe, _scenario == EquipmentScenario.BaseThreat ? ThreatHex : FarHex, false,
                foeField.ToArray()));

            if (_scenario == EquipmentScenario.Attack)
            {
                var attack = new AttackIntent
                {
                    Target = AttackTargetRef.For(FoeCitadel, foe, AttackTargetKind.Citadel),
                    Phase = AttackMissionPhase.Assault, OperationStarted = true,
                    PrimaryArmyId = _field.Id, RecoveryBaseHex = Citadel, SupportReturnHex = Citadel,
                };
                var intent = new MissionIntent { Kind = MissionKind.Attack, Status = IntentStatus.Active,
                    Objective = attack, PreferredMoverArmyId = _field.Id };
                intent.IntentKey = MissionIntentKey.For(intent);
                MissionIntentRegistry.GetOrCreate(me).Put(intent);
            }

            // The player's turn start (as AiTurnController.RunTurn opens it: the memory clock is the
            // turn's, so a sighting made now is fresh), then what it sees: every enemy army and the
            // enemy Citadel.
            Game.Turns.StrategicTurnEffects.BeginPlayer(me);
            AiMapMemory.OnTurnStarted(me, StandTurn);
            foreach (ArmyData enemy in _enemies)
                AiMapMemory.ObserveForTest(me, enemy);
            BuildingData foeBase = BuildingRegistry.FindAt(FoeCitadel);
            if (foeBase != null)
                AiMapMemory.RememberBuildingForTest(me, new AiMapMemory.KnownBuilding(FoeCitadel, foe,
                    foeBase.IsStartingCitadel, null, isBase: foeBase.IsBase, defense: foeBase.Defense,
                    seenTurn: StandTurn));

            _notes.AddRange(c.Lines.Where(l => l.StartsWith("[stand]", StringComparison.Ordinal)));
            _offered = AiArmyRoles.DevelopmentModes
                .SelectMany(mode => ResearchProductionSystem.OfferedCards(c.Ctx.ResearchProductionCatalog, mode, me))
                .Where(d => d != null).Distinct().ToList();
            SetResources(c.Root);
            return true;
        }

        // The resources of the run, from the costs of the offered cards.
        private void SetResources(PlayerRoot root)
        {
            int Cost(CardDefinition d, ResourceType t) => Math.Max(0, d.resourceCost?.Get(t) ?? 0);
            var max = ResourceBundle.All.ToDictionary(t => t, t => _offered.Count > 0 ? _offered.Max(d => Cost(d, t)) : 0);
            var target = new Dictionary<ResourceType, int>();
            switch (_resources)
            {
                case EquipmentResources.Rich:
                    foreach (ResourceType t in ResourceBundle.All) target[t] = 2 * max[t] + 2;
                    break;
                case EquipmentResources.Poor:
                {
                    CardDefinition cheapest = _offered.OrderBy(d => ResourceBundle.All.Sum(t => Cost(d, t)))
                        .ThenBy(d => d.authoredKey, StringComparer.Ordinal).FirstOrDefault();
                    foreach (ResourceType t in ResourceBundle.All) target[t] = cheapest != null ? Cost(cheapest, t) : 0;
                    _notes.Add($"poor: the cheapest offered card is {cheapest?.displayName ?? "-"}");
                    break;
                }
                case EquipmentResources.Skewed:
                {
                    List<ResourceType> used = ResourceBundle.All.Where(t => max[t] > 0).ToList();
                    if (used.Count == 0) used = ResourceBundle.All.ToList();
                    ResourceType zero = used[_resourceRng.Next(used.Count)];
                    foreach (ResourceType t in ResourceBundle.All) target[t] = t == zero ? 0 : 2 * max[t] + 2;
                    _notes.Add($"skewed: {zero} = 0");
                    break;
                }
                default:
                    foreach (ResourceType t in ResourceBundle.All) target[t] = _resourceRng.Next(max[t] + 1);
                    break;
            }
            foreach (ResourceType t in ResourceBundle.All)
                root.AddResource(t, target[t] - root.GetResource(t));
        }

        // ---- report ---------------------------------------------------------------------------
        private static string F(float v) => v.ToString("0.00", CultureInfo.InvariantCulture);

        private static string Resources(PlayerRoot root) => string.Join(" ", ResourceBundle.All.Select(t =>
            $"{DevelopmentInvestmentGate.Abbrev(t)}{root.GetResource(t)}"));

        private static string Cost(CardDefinition d)
        {
            List<ResourceType> paid = ResourceBundle.All.Where(t => (d?.resourceCost?.Get(t) ?? 0) > 0).ToList();
            return paid.Count == 0 ? "free"
                : string.Join(" ", paid.Select(t => $"{DevelopmentInvestmentGate.Abbrev(t)}{d.resourceCost.Get(t)}"));
        }

        private static string Tags(IEnumerable<UnitTypeTag> tags) =>
            tags == null || !tags.Any() ? "" : " [" + string.Join(",", tags.OrderBy(t => t.ToString(), StringComparer.Ordinal)) + "]";

        private static string Stats(UnitData u)
        {
            WorthIt.DefenderProfile p = WorthIt.FromLiveUnit(u);
            return $"{u.Name}{(u.IsHero ? " (hero)" : "")} A{u.Attack} D{u.Defense} HP{u.HitPointsMax} I{u.Initiative} "
                + $"M{u.MoveMax}{(p.HasCeramicArmor ? " ceramic" : "")}{Tags(u.TypeTags)}"
                + (u.Equipment != null ? $" eq={u.Equipment.displayName}" : "")
                + (u.Mutator != null ? $" mut={u.Mutator.displayName}" : "");
        }

        private static string Stats(CardData c)
        {
            CardDefinition d = c.Definition;
            return $"{d.displayName}{(d.cardType == CardType.Hero ? " (hero)" : "")} A{d.attack} D{d.defenseRating} "
                + $"HP{d.hitPoints} I{d.initiative} M{d.moveMax}{Tags(d.unitTypeTags)}";
        }

        private static string Profile(WorthIt.DefenderProfile p) =>
            $"A{F(p.Attack)} D{F(p.Defense)} HP{F(p.HitPoints)} I{p.Initiative}{(p.HasCeramicArmor ? " ceramic" : "")}"
            + $"{(p.IsHero ? " hero" : "")}{Tags(p.TypeTags)}";

        private static string Army(ArmyData a) => $"#{a.Id} ({a.Hex.Q},{a.Hex.R}){(a.IsGarrison ? " garrison" : " field")}";

        private string Report(TurnStandCase c)
        {
            PlayerSetupData me = c.Me;
            var sb = new StringBuilder();
            WorldSnapshot snap = WorldAnalysis.Scan(me, c.Root, c.Hand, c.Ctx, MissionIntentRegistry.GetOrCreate(me));

            // The game's own window for these resources (two turns alike), then the stand's open one.
            DevelopmentInvestmentGate.Clear();
            DevelopmentInvestmentGate.Observe(me, new WorldSnapshot { TurnNumber = StandTurn - 1,
                Development = snap.Development, Economy = snap.Economy, Self = snap.Self });
            DevelopmentInvestmentGate.Observe(me, snap);
            string gameWindow = DevelopmentInvestmentGate.OpenMask(me, StandTurn);
            DevelopmentInvestmentGate.Clear();
            var open = new ResourceBundle();
            foreach (ResourceType t in ResourceBundle.All) open.Add(t, 1f);
            for (int turn = StandTurn - 1; turn <= StandTurn; turn++)
                DevelopmentInvestmentGate.Observe(me, new WorldSnapshot { TurnNumber = turn,
                    Development = new DevelopmentReadiness { InvestmentSurplusByType = open } });

            sb.AppendLine($"resources {Resources(c.Root)} AP {c.Root.ActionPoints}; investment window: "
                + $"game {gameWindow}, stand {DevelopmentInvestmentGate.OpenMask(me, StandTurn)}");
            foreach (string note in _notes) sb.AppendLine("  " + note);

            sb.AppendLine("-- own");
            foreach (ArmyData a in new[] { _garrison, _field })
            {
                MissionIntent task = MissionIntentRegistry.GetOrCreate(me).All.FirstOrDefault(i =>
                    i.Status == IntentStatus.Active && i.PreferredMoverArmyId == a.Id);
                sb.AppendLine($"  army {Army(a)}{(task != null ? " task " + task.Kind : "")}");
                foreach (UnitData u in a.Members.Where(u => u != null)) sb.AppendLine("    " + Stats(u));
            }
            sb.AppendLine("  hand");
            foreach (CardData card in c.Hand.Hand.Where(h => h?.Definition != null)) sb.AppendLine("    " + Stats(card));
            List<int> threats = EquipmentUpgradeValuation.NearThreatArmyIds(snap, Citadel);
            sb.AppendLine("-- enemy" + (threats.Count > 0 ? $" (near threat to the Citadel: #{string.Join(", #", threats)})" : ""));
            foreach (ArmyData a in _enemies)
            {
                AssetThreatSnapshot toCitadel = snap.Threat?.Threats?.FirstOrDefault(t =>
                    t.Contact?.Army?.ArmyId == a.Id && t.Asset.Hex.Equals(Citadel));
                sb.AppendLine($"  army {Army(a)}"
                    + (toCitadel?.EnemyEta != null ? $" eta to the Citadel {toCitadel.EnemyEta}" : ""));
                foreach (UnitData u in a.Members.Where(u => u != null)) sb.AppendLine("    " + Stats(u));
            }

            if (_listCatalog)
            {
                sb.AppendLine("-- offered (the faction's catalog under the deck's blueprints)");
                foreach (ResearchProductionMode mode in AiArmyRoles.DevelopmentModes)
                    foreach (CardDefinition d in ResearchProductionSystem.OfferedCards(c.Ctx.ResearchProductionCatalog, mode, me)
                                 .Where(d => d != null).OrderBy(d => d.displayName, StringComparer.Ordinal))
                        sb.AppendLine($"  {mode} {d.displayName} {(d.equipment != null ? d.attachmentSlot.ToString() : d.cardType.ToString())} "
                            + $"cost {Cost(d)} AP{d.apCost} fate{d.fate}");
            }
            List<string> unaffordable = _offered.Where(d => !ResearchProductionSystem.CanAffordCard(c.Root, d))
                .Select(d => d.displayName).OrderBy(n => n, StringComparer.Ordinal).ToList();
            sb.AppendLine($"-- affordable {_offered.Count - unaffordable.Count} of {_offered.Count}"
                + (unaffordable.Count > 0 && unaffordable.Count < _offered.Count
                    ? "; unaffordable: " + string.Join(", ", unaffordable) : ""));

            Choice(sb, snap, c);
            return sb.ToString();
        }

        private static string Gain(EquipmentUpgradeValuation.EquipmentDelta g) =>
            $"{F(g.Total)} (combat {F(g.Combat)}, tactical {F(g.Tactical)})";

        // The AI's own choice on this world: DevelopmentOpportunityEvaluator.Enumerate with every
        // recipient verdict it took (RecipientTraceForTest), read per host, then its ranking.
        private void Choice(StringBuilder sb, WorldSnapshot snap, TurnStandCase c)
        {
            List<MissionIntent> active = MissionIntentRegistry.GetOrCreate(c.Me).All
                .Where(i => i != null && i.Status == IntentStatus.Active).ToList();
            var traces = new List<DevelopmentOpportunityEvaluator.RecipientTrace>();
            // A turn's own log scope (AiV2Trace.BeginMain resets it every turn).
            AiDebugLog.ResetDedupScope();
            int firstLine = c.Lines.Count;
            List<DevelopmentOpportunity> ops;
            DevelopmentOpportunityEvaluator.RecipientTraceForTest = traces.Add;
            try
            {
                ops = DevelopmentOpportunityEvaluator.Enumerate(snap, c.Me, c.Root, c.Hand, c.Ctx, active);
            }
            finally
            {
                DevelopmentOpportunityEvaluator.RecipientTraceForTest = null;
            }

            int outputs = traces.Select(t => t.Equipment).Distinct().Count();
            sb.AppendLine($"-- hosts ({outputs} READY attachment outputs were priced against the recipients)");
            var hosts = new List<(string Label, UnitData Unit, CardData Card)>();
            foreach (ArmyData a in new[] { _garrison, _field })
                foreach (UnitData u in a.Members.Where(u => u != null))
                    hosts.Add(($"{Stats(u)} in army {Army(a)}", u, null));
            foreach (CardData card in snap.Self.Hand.Where(h => h?.Definition != null
                         && (h.Definition.cardType == CardType.Unit || h.Definition.cardType == CardType.Hero)))
                hosts.Add(($"{Stats(card)} in hand", null, card));

            foreach ((string label, UnitData unit, CardData card) in hosts)
            {
                var context = EquipmentUpgradeValuation.RecipientContextForTest(snap, card, unit);
                sb.AppendLine($"  HOST {label}");
                string task = EquipmentUpgradeValuation.EquipmentPurposeLabel(snap, card, unit);
                sb.AppendLine($"    purpose {task}"
                    + (context.Purpose != null ? $" (task {context.Purpose.Kind})" : "")
                    + (context.DefendedHex.HasValue ? $" (holds ({context.DefendedHex.Value.Q},{context.DefendedHex.Value.R}) under a near threat)" : ""));

                // The own army as the valuation reads it (EquipmentUpgradeValuation.ApplyOwnArmy).
                EfficiencyContext own = context.OwnArmy;
                if (context.Army == null)
                    sb.AppendLine("    own army: none (a hand card is priced on its own)");
                else
                {
                    List<string> others = context.Army.Members.Where(m => m != null && !ReferenceEquals(m, unit))
                        .Select(m => m.Name).ToList();
                    sb.AppendLine($"    own army {Army(context.Army)} with: {(others.Count > 0 ? string.Join(", ", others) : "nobody")}");
                    sb.AppendLine($"      read: commander initiative +{own.HostCommanderInitiative}, slowest other "
                        + $"{(own.OtherSpeedMin == int.MaxValue ? "-" : "M" + own.OtherSpeedMin)}, others' recce radius "
                        + $"{own.OtherRecceRadius}, others' anti-air {own.OtherAntiAirCarriers}, allies for area attacks "
                        + $"{own.ExplosionAllies?.Count ?? 0}"
                        + ((unit?.IsHero ?? false) ? $", fighters' mean attack {F(own.ArmyAttack)}, commands a field army "
                            + (own.CommandsFieldArmy ? "yes" : "no") : ""));
                }

                sb.AppendLine(context.WorldComposition
                    ? "    dressed against: the world composition (no fight known for its purpose)"
                    : "    dressed against: its purpose's fight");
                int world = 0;
                foreach (WorthIt.DefendingArmy o in context.Opposition)
                    sb.AppendLine($"      {(o.ArmyId.HasValue ? "#" + o.ArmyId : "known enemy army " + ++world)}: "
                        + string.Join("; ", o.Units.Select(Profile)));

                List<DevelopmentOpportunityEvaluator.RecipientTrace> mine = traces.Where(t =>
                    ReferenceEquals(t.Unit, unit) && ReferenceEquals(t.Card, card)).ToList();
                if (mine.Count == 0)
                    sb.AppendLine("    variants: no READY output was priced for it");
                foreach (var t in mine.Where(t => t.Accepted).OrderByDescending(t => t.Gain.Total)
                             .ThenBy(t => t.Equipment.displayName, StringComparer.Ordinal))
                    sb.AppendLine($"    + {Gain(t.Gain)} {t.Equipment.displayName} [{t.Equipment.attachmentSlot}] {t.Mode}"
                        + (Math.Abs(t.ProductionScale - 1f) > 0.001f ? $" made lately x{F(t.ProductionScale)}" : ""));
                List<string> noGain = mine.Where(t => t.Priced && t.Legal && t.NoNeed)
                    .Select(t => t.Equipment.displayName).OrderBy(n => n, StringComparer.Ordinal).ToList();
                if (noGain.Count > 0) sb.AppendLine($"    no gain {noGain.Count}: " + string.Join(", ", noGain));
                List<string> covered = mine.Where(t => t.Priced && t.Legal && !t.NoNeed && t.PendingCovers)
                    .Select(t => t.Equipment.displayName).OrderBy(n => n, StringComparer.Ordinal).ToList();
                if (covered.Count > 0) sb.AppendLine($"    a card in hand already covers it {covered.Count}: " + string.Join(", ", covered));
                var misfit = mine.Where(t => t.Priced && !t.Legal).ToList();
                if (misfit.Count > 0)
                    sb.AppendLine($"    does not fit {misfit.Count}: " + string.Join("; ", misfit
                        .GroupBy(t => (t.Why ?? "").Replace(t.Equipment.displayName, "*"))
                        .OrderByDescending(g => g.Count()).Select(g => $"{g.Key} x{g.Count()}")));
                int unpriced = mine.Count(t => !t.Priced);
                if (unpriced > 0)
                    sb.AppendLine($"    not priced for {unpriced} outputs: a required recipient had already taken them");

                List<string> chosen = ops.Select((op, i) => (op, i)).Where(x =>
                        ReferenceEquals(x.op.RecipientUnit, unit) && ReferenceEquals(x.op.RecipientCard, card))
                    .Select(x => $"#{x.i + 1} {x.op.Card?.displayName} (value {F(x.op.BaseValue)})").ToList();
                sb.AppendLine(chosen.Count > 0 ? "    CHOSEN " + string.Join(", ", chosen) : "    chosen: nothing for it");
            }

            sb.AppendLine("-- AI choice: DevelopmentOpportunityEvaluator.Enumerate (best first)");
            if (ops.Count == 0) sb.AppendLine("  nothing admitted");
            int rank = 0;
            foreach (DevelopmentOpportunity op in ops)
            {
                string recipient = op.RecipientUnit?.Name ?? op.RecipientCard?.Definition?.displayName;
                sb.AppendLine($"  {++rank}. {(op.IsPreparation ? "PREPARE " + op.PreparationKind : "READY")} {op.Mode} "
                    + $"{op.Card?.displayName ?? "-"}{(recipient != null ? " -> " + recipient : "")} "
                    + $"value {F(op.BaseValue)} success {F(op.SuccessChance)}");
                if (!string.IsNullOrEmpty(op.Explain)) sb.AppendLine("     " + op.Explain);
            }
            // The site lines and every other Development line; the admitted ones are printed above.
            List<string> dev = c.Lines.Skip(firstLine).Where(l => l.Contains("[AI][V2][Dev]"))
                .Select(l => l.Substring(l.IndexOf("[AI][V2][Dev]", StringComparison.Ordinal)))
                .Where(l => !l.StartsWith("[AI][V2][Dev]   ready ", StringComparison.Ordinal)
                    && !l.StartsWith("[AI][V2][Dev]   prepare ", StringComparison.Ordinal))
                .Distinct().ToList();
            if (dev.Count > 0)
            {
                sb.AppendLine("  log");
                foreach (string l in dev) sb.AppendLine("    " + l);
            }
        }
    }
}
#endif
