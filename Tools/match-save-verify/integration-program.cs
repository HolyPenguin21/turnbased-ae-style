using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Game.Ai;
using Game.Ai.V2;
using Game.Aviation;
using Game.Cards;
using Game.Core;
using Game.Economy;
using Game.HexGrid;
using Game.Map;
using Game.Players;
using Game.Saves;
using Game.Setup;
using Game.Terrain;
using Game.Turns;

// Native construction only: initialize collection fields without Unity Object constructors.
// Production owners subsequently capture/restore these fields through their real boundaries.
internal static class IntegrationNative
{
    internal static int Frame = 100;
    internal static int SceneHandle = 1;
    internal static string ProfileDirectory;
    internal static MatchSaveAssetManifest Manifest;
    internal static T New<T>() where T : class
    {
        var value=(T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        for(Type type=typeof(T);type!=null && type.Assembly==typeof(GameConfig).Assembly;type=type.BaseType)
            foreach(var field in type.GetFields(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.DeclaredOnly))
            {
                // Unity runs a MonoBehaviour's field initializers; emulate them for collections and
                // for readonly game-model fields (e.g. GameTurnController._accountOutcome).
                bool modelField=field.IsInitOnly && field.FieldType.IsClass && field.FieldType.Assembly==typeof(GameConfig).Assembly
                    && !typeof(UnityEngine.Object).IsAssignableFrom(field.FieldType);
                if((!field.FieldType.IsGenericType && !modelField) || field.FieldType.GetConstructor(Type.EmptyTypes)==null) continue;
                field.SetValue(value,Activator.CreateInstance(field.FieldType));
            }
        if(value is PlayerRoot root) root.RestoreEconomyState(new PlayerEconomyState());
        return value;
    }
}
internal static class IntegrationProgram
{
    private static readonly HexCoord Home = new HexCoord(0,0);
    private static int checks;
    private static void Check(bool condition,string message) { if(!condition)throw new Exception(message); }
    private static void Set(object value,string name,object field) => value.GetType().GetField(name,BindingFlags.NonPublic|BindingFlags.Instance).SetValue(value,field);
    private static void Invoke(object value,string name) { try{value.GetType().GetMethod(name,BindingFlags.NonPublic|BindingFlags.Instance).Invoke(value,null);}catch(TargetInvocationException ex){throw ex.InnerException;} }
    private static void SameIds(MatchIdentityState state)
    {
        var now=MatchIdentityState.Capture();
        Check(state.ArmyHighWaterMark==now.ArmyHighWaterMark && state.UnitHighWaterMark==now.UnitHighWaterMark && state.CardHighWaterMark==now.CardHighWaterMark,"decode/rejection changed issued IDs");
    }
    private static int Main()
    {
        string directory=Path.Combine(Path.GetTempPath(),"full-file-"+Guid.NewGuid().ToString("N"));
        try { VerifyGrowth();VerifyGrowthLayouts();Run(directory);Console.WriteLine("PASS "+checks+" full-file production codec/transaction checks (native creation, UI and rendering adapted; no Unity scene executed)");return 0; }
        catch(Exception ex){Console.WriteLine("FAIL full-file integration: "+ex);return 1;}
        finally { if(Directory.Exists(directory))Directory.Delete(directory,true); }
    }
    // Distance of a decoration's centre from its target's centre line, toward the source.
    private static float SourceSide(MapGrowth.Decoration entry)
    {
        var offset = MapGrowth.Offset(entry.Source, entry.Target, entry.Slot);
        float dq = entry.Source.Q - entry.Target.Q, dr = entry.Source.R - entry.Target.R;
        float x = 1.5f * dq, z = 1.7320508f * (dr + dq * 0.5f), length = (float)Math.Sqrt(x * x + z * z);
        return (offset.x * x + offset.z * z) / length;
    }
    private static void VerifyGrowth()
    {
        var terrain = new TerrainTypeEntry { terrainName = "Plain",
            resourceYields = new ResourceYields { energy = 1, materials = 1 } };
        var citadelHex = new HexCoord(4, 0);
        var target = new HexCoord(1, 0);
        var map = IntegrationNative.New<HexMap>();
        var cells = HexGridMath.Neighbors(citadelHex).ToDictionary(hex => hex, _ => terrain);
        cells.Add(citadelHex, terrain);
        cells.Add(Home, terrain); cells.Add(target, terrain);
        cells.Add(new HexCoord(0, 1), new TerrainTypeEntry { contentKey = "terrain.desert.mountains" });
        cells.Add(new HexCoord(-1, 1), new TerrainTypeEntry { contentKey = "terrain.arid.mountains" });
        cells.Add(new HexCoord(-1, 0), new TerrainTypeEntry { terrainName = HexMap.CityRuinsTerrainName });
        cells.Add(new HexCoord(0, -1), new TerrainTypeEntry { blocksGroundMovement = true });
        map.SetData(5, 1, cells);
        var site = new BuildingData { Hex = Home, HasTieredUnlock = false };
        site.Abilities.Add(UnitAbilities.CollectEnergy);
        site.FacilitySlots[0] = new FacilityData();
        site.FacilitySlots[0].Abilities.Add(UnitAbilities.CollectMaterials);
        var citadel = new BuildingData { Hex = citadelHex, IsBase = true, IsStartingCitadel = true };
        var baseOnTarget = new BuildingData { Hex = target, IsBase = true };
        BuildingRegistry.GrowthSiteChanged += map.Growth.SiteChanged;
        try
        {
            BuildingRegistry.Register(citadelHex, citadel);
            BuildingRegistry.Register(target, baseOnTarget);
            map.Growth.EnsureStarted("growth", 1);
            // A citadel grows every third round: rounds 4, 7, 10, ...
            map.Growth.AdvanceRound(2);
            map.Growth.AdvanceRound(3);
            Check(map.Growth.AtSource(citadelHex).Count == 0, "citadel grew before round 4");
            map.Growth.AdvanceRound(4);
            Check(map.Growth.AtSource(citadelHex).Select(x => x.Target).Distinct().Count() == 1
                && map.Growth.AtSource(citadelHex).Count >= 1 && map.Growth.AtSource(citadelHex).Count <= 2,
                "the first citadel wave must add 1-2 districts to one neighbour in round 4");
            int before = map.Growth.AtSource(citadelHex).Count;
            map.Growth.AdvanceRound(5);
            BuildingRegistry.Register(Home, site);
            map.Growth.AdvanceRound(6);
            Check(map.Growth.AtSource(citadelHex).Count == before, "citadel grew before its third round");
            Check(map.Growth.AtSource(Home).Count == 0, "growth on placement round + 1");
            map.Growth.AdvanceRound(7);
            Check(map.Growth.AtSource(citadelHex).Count - before >= 1 && map.Growth.AtSource(citadelHex).Count - before <= 2
                && map.Growth.AtSource(citadelHex).Skip(before).Select(x => x.Target).Distinct().Count() == 1,
                "the second citadel wave (round 7) must add 1-2 districts to one neighbour");
            Check(map.Growth.Capture().Sources.Single(x => x.Hex.Equals(citadelHex)).NextRound == 10,
                "the next citadel wave is three rounds later");
            Check(map.Growth.AtSource(Home).Count == 0, "placed on an ineligible hex");
            var failed = map.Growth.Capture().Sources.Single(x => x.Hex.Equals(Home));
            Check(failed.Waves == 0 && failed.NextRound == 9, "blocked attempt consumed a wave");
            BuildingRegistry.Unregister(target);
            map.Growth.AdvanceRound(9);
            map.Growth.AdvanceRound(9);
            var districts = map.Growth.AtSource(citadelHex);
            Check(districts.Where(x => !MapGrowth.IsOwnHex(x)).Select(x => x.Target).Distinct().Count() <= 4
                && districts.Count(MapGrowth.IsOwnHex) <= 2
                && districts.GroupBy(x => x.Target).All(g => g.Count() <= 3 && g.Select(x => x.Kind).Distinct().Count() == g.Count()),
                "a citadel holds at most four neighbours with up to 3 districts and 2 in its own hex, of different kinds");
            Check(districts.Where(x => !MapGrowth.IsOwnHex(x)).All(x => SourceSide(x) >= MapGrowth.Radius(x.Kind) - 0.0001f),
                "a district must stay on the citadel's side of its hex, short of the centre");
            Check(map.Growth.AtSource(Home).Select(x => x.Kind).Distinct().Count() == 2 && map.Growth.AtSource(Home).Count == 2,
                "a wave must place each resource once and check shared target occupancy");
            Check(map.Growth.AtSource(Home).All(x => SourceSide(x) >= MapGrowth.Radius(x.Kind) - 0.0001f),
                "an extraction prop must stay on its site's side of the hex, short of the centre");
            var mirror = map.Growth.Decorations.ToDictionary(
                x => (x.Source, x.Target, x.Slot), x => x.MirrorX);
            Check(mirror.Values.Distinct().Count() == 2, "growth should use both sprite orientations");
            var first = MatchSaveJson.Serialize(map.Growth.Capture());
            var saved = MatchSaveJson.Deserialize<MapGrowth.SavedState>(first);
            using (MatchRestoreScope.Begin()) map.Growth.Restore(saved, "growth", 9);
            Check(MatchSaveJson.Serialize(map.Growth.Capture()) == first, "growth layout changed on restore");
            Check(map.Growth.Decorations.All(x => mirror[(x.Source, x.Target, x.Slot)] == x.MirrorX),
                "restoring growth must retain sprite orientation");
            // Scenery never rejects a save: what no longer fits is dropped and schedules are clamped.
            var damaged = MatchSaveJson.Deserialize<MapGrowth.SavedState>(first);
            var damagedCitadel = damaged.Sources.Single(x => x.Hex.Equals(citadelHex));
            int citadelPlacements = damagedCitadel.Placements.Length;
            damagedCitadel.Waves = 99; damagedCitadel.NextRound = 1; damagedCitadel.Placements[0].Variant = 99;
            damaged.Sources = damaged.Sources.Where(x => !x.Hex.Equals(Home)).ToArray();
            using (MatchRestoreScope.Begin()) map.Growth.Restore(damaged, "growth", 9);
            var repaired = map.Growth.Capture();
            var repairedCitadel = repaired.Sources.Single(x => x.Hex.Equals(citadelHex));
            Check(repairedCitadel.Waves == 12 && repairedCitadel.NextRound == 0 && repairedCitadel.Placements.Length == citadelPlacements - 1,
                "invalid citadel growth was not repaired");
            var restarted = repaired.Sources.Single(x => x.Hex.Equals(Home));
            Check(restarted.Waves == 0 && restarted.NextRound == 11 && restarted.Placements.Length == 0,
                "a site without saved growth did not restart");
            using (MatchRestoreScope.Begin()) map.Growth.Restore(saved, "growth", 9);
            Check(MatchSaveJson.Serialize(map.Growth.Capture()) == first, "growth layout changed on second restore");

            using (var mutation = VisionSystem.BeginMutation())
            {
                BuildingRegistry.Register(target, baseOnTarget);
                BuildingRegistry.Unregister(target);
                mutation.Discard();
            }
            Check(map.Growth.AtSource(Home).Count == 2, "rolled back construction erased decoration");
            site.FacilitySlots[0] = null;
            BuildingRegistry.NotifyGrowthSiteChanged(Home);
            Check(map.Growth.AtSource(Home).Single().Kind == MapGrowth.Kind.Energy, "lost slot did not remove its own decoration");
            BuildingRegistry.Register(target, baseOnTarget);
            Check(map.Growth.AtSource(Home).Count == 0, "construction did not clear target decorations");
            BuildingRegistry.Unregister(target);
            map.Growth.AdvanceRound(11);
            Check(map.Growth.AtSource(Home).Count == 1, "second successful resource wave missing");
            BuildingRegistry.Unregister(Home);
            Check(!map.Growth.Capture().Sources.Any(x => x.Hex.Equals(Home))
                && !map.Growth.Decorations.Any(x => x.Source.Equals(Home)), "razing left decoration records");
            map.ClearGrowth();
            Check(!map.Growth.Decorations.Any() && map.Growth.Capture().Sources.Length == 0, "map reuse retained growth");
            checks++;
            Console.WriteLine("PASS growth deadlines, terrain, shared occupancy, rollback, removal and detached restore");
        }
        finally
        {
            BuildingRegistry.GrowthSiteChanged -= map.Growth.SiteChanged;
            BuildingRegistry.Clear();
        }
    }
    // Six free neighbours: every wave adds 1-2 districts to one neighbour, started neighbours
    // are picked again, and the citadel ends with four full neighbours (3, or 2 above/below).
    private static void VerifyCitadelWaves()
    {
        var plain = new TerrainTypeEntry { terrainName = "Plain" };
        var centre = new HexCoord(0, 0);
        var map = IntegrationNative.New<HexMap>();
        var cells = HexGridMath.Neighbors(centre).ToDictionary(hex => hex, _ => plain);
        cells.Add(centre, plain);
        map.SetData(1, 1, cells);
        BuildingRegistry.GrowthSiteChanged += map.Growth.SiteChanged;
        try
        {
            BuildingRegistry.Register(centre, new BuildingData { Hex = centre, IsBase = true, IsStartingCitadel = true });
            map.Growth.EnsureStarted("waves", 1);
            var grownIn = new Dictionary<HexCoord, int>();
            int count = 0;
            for (int round = 2; round <= 90; round++)
            {
                map.Growth.AdvanceRound(round);
                var all = map.Growth.AtSource(centre);
                if (all.Count == count) continue;
                var added = all.Skip(count).ToArray();
                Check(added.Length <= 2 && added.Select(x => x.Target).Distinct().Count() == 1,
                    "round " + round + ": a wave must add 1-2 districts to a single neighbour");
                grownIn[added[0].Target] = grownIn.TryGetValue(added[0].Target, out int waves) ? waves + 1 : 1;
                count = all.Count;
            }
            var final = map.Growth.AtSource(centre);
            Check(final.Where(x => !MapGrowth.IsOwnHex(x)).Select(x => x.Target).Distinct().Count() == 4, "the citadel must end with four neighbours");
            Check(final.Count(MapGrowth.IsOwnHex) == 2, "the citadel's own plain hex must end with two districts");
            Check(final.GroupBy(x => x.Target).All(g => g.Select(x => x.Kind).Distinct().Count() == g.Count()
                && g.Count() == (g.Key.Equals(centre) || g.Key.Q == 0 ? 2 : 3)), "each neighbour must end full: 3, or 2 straight above/below and in the own hex");
            Check(grownIn.Values.Any(waves => waves > 1), "a started neighbour must be picked again by a later wave");
        }
        finally
        {
            BuildingRegistry.GrowthSiteChanged -= map.Growth.SiteChanged;
            BuildingRegistry.Clear();
        }
    }

    // Each neighbour direction alone: a citadel fills it with 3 districts (2 straight above or
    // below, beside the resource row and the label), an extraction site with 2 props.
    private static void VerifyGrowthLayouts()
    {
        var plain = new TerrainTypeEntry { terrainName = "Plain", resourceYields = new ResourceYields { energy = 1, materials = 1 } };
        var centre = new HexCoord(0, 0);
        foreach (var (dq, dr) in HexGridMath.NeighborDirectionsByEdge)
            foreach (bool citadel in new[] { true, false })
            {
                var map = IntegrationNative.New<HexMap>();
                var neighbour = new HexCoord(dq, dr);
                map.SetData(1, 1, new Dictionary<HexCoord, TerrainTypeEntry> { { centre, plain }, { neighbour, plain } });
                var building = citadel ? new BuildingData { Hex = centre, IsBase = true, IsStartingCitadel = true }
                    : new BuildingData { Hex = centre, HasTieredUnlock = false };
                if (!citadel) { building.Abilities.Add(UnitAbilities.CollectEnergy); building.Abilities.Add(UnitAbilities.CollectMaterials); }
                BuildingRegistry.GrowthSiteChanged += map.Growth.SiteChanged;
                try
                {
                    BuildingRegistry.Register(centre, building);
                    map.Growth.EnsureStarted("layout", 1);
                    for (int round = 2; round <= 40; round++) map.Growth.AdvanceRound(round);
                    int expected = citadel && dq == 0 ? 2 : citadel ? 3 : 2;
                    var placed = map.Growth.AtSource(centre);
                    // A citadel on plain ground also grows two districts in its own hex.
                    Check(placed.Count(x => x.Target.Equals(neighbour)) == expected && placed.Count(MapGrowth.IsOwnHex) == (citadel ? 2 : 0)
                        && placed.All(x => x.Target.Equals(neighbour) || MapGrowth.IsOwnHex(x)),
                        $"{(citadel ? "citadel" : "extraction")} layout toward ({dq},{dr}) holds {placed.Count}, expected {expected} (+2 own for a citadel)");
                }
                finally
                {
                    BuildingRegistry.GrowthSiteChanged -= map.Growth.SiteChanged;
                    BuildingRegistry.Clear();
                }
            }
        VerifyCitadelWaves();
        checks++;
        Console.WriteLine("PASS growth layouts: citadel 3 per neighbour (2 above/below) + 2 in its own hex, extraction 2, on the source's side; citadel waves");
    }

    private static HexMap Map(GameConfig config,HexMapLayout layout)
    {
        var map=IntegrationNative.New<HexMap>();
        map.SetData(layout.FieldRadius,layout.OuterRadius,layout.Cells.ToDictionary(c=>new HexCoord(c.Q,c.R),c=>config.mapGeneration.terrainTypes.Single(t=>t.ContentKey==c.TerrainKey)));
        map.SetLayout(layout);return map;
    }
    private static GameTurnController Turns(GameConfig config,HexSelectionController selection)
    {
        var turns=IntegrationNative.New<GameTurnController>();Set(turns,"gameConfig",config);Set(turns,"hexSelectionController",selection);return turns;
    }
    private static void Run(string directory)
    {
        IntegrationNative.ProfileDirectory=Path.Combine(directory,"profile");
        IntegrationNative.Manifest=IntegrationNative.New<MatchSaveAssetManifest>();IntegrationNative.Manifest.ContentFingerprint=new string('a',64);
        var config=IntegrationNative.New<GameConfig>();
        config.extractionFacilityCards=new CardDefinition[4];
        config.collectionDeckCatalog=IntegrationNative.New<StartingDeckCatalog>();
        config.collectionResearchCatalog=IntegrationNative.New<ResearchProductionCatalog>();
        var faction=IntegrationNative.New<FactionCardCatalog>();faction.faction=Faction.IronConcord;
        var card=new CardDefinition {authoredKey="file.unit",displayName="Frozen deck card",faction=faction.faction,cardType=CardType.Unit,deckCopyLimit=4};
        faction.cards.Add(card);config.collectionDeckCatalog.catalogs.Add(faction);
        config.mapGeneration=IntegrationNative.New<MapGenerationSettings>();
        config.mapGeneration.radius=0;config.mapGeneration.complexCount=0;
        config.mapGeneration.terrainTypes.Add(new TerrainTypeEntry {contentKey="file.terrain",terrainName="Plain"});
        var layout=new HexMapLayout {FieldRadius=0,OuterRadius=1,Biome=Biome.Arid,Alpha=1,Cells=new[]{new MapLayoutCell{TerrainKey="file.terrain",TextureKey="texture.none"}}};
        var human=new PlayerSetupData{PlayerId="human",Nickname="Human",IsHuman=true,Faction=faction.faction};
        var ai=new PlayerSetupData{PlayerId="ai",Nickname="AI",Faction=faction.faction,ColorIndex=1};
        human.Hand=new PlayerHandData(new[]{card,card},0,4);human.Hand.SetCurrentTurn(7);human.Hand.AddCard(new CardData(card));
        human.MatchLoadout=new MatchLoadout(new Game.Progression.SavedDeck {deckId="saved-deck",name="Original",faction=faction.faction,mainCards=new List<DeckCardEntry>{new DeckCardEntry{cardKey=card.authoredKey,count=1}}},new DeckRules(config.collectionDeckCatalog,config.collectionResearchCatalog),_=>1);
        human.BlueprintQuota=new BlueprintQuota(human.MatchLoadout);
        var aiHand=new AiHandData(null,ai.Faction,0);aiHand.SetCurrentTurn(6);aiHand.AddCard(new CardData(card));AiHandRegistry.RegisterRestored(ai,aiHand);
        var eliminated=new PlayerSetupData{PlayerId="eliminated",Nickname="Eliminated",Faction=faction.faction,ColorIndex=2,IsEliminated=true};
        GameSession.Players=new List<PlayerSetupData>{human,ai,eliminated};
        PlayerRootRegistry.Register(ai,PlayerRoot.Create(ai,"AI"));PlayerRootRegistry.Register(eliminated,PlayerRoot.Create(eliminated,"Eliminated"));
        typeof(GameSession).GetField("<MatchId>k__BackingField",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,"full-file-match");
        var root=PlayerRoot.Create(human,"Human");PlayerRootRegistry.Register(human,root);
        root.RestoreEconomyState(new PlayerEconomyState{ActionPoints=3,Tech=11,InitiativeContributions=new List<ResourceType>{ResourceType.Tech,ResourceType.Human}});
        var army=new ArmyData {Owner=human,Hex=Home,Name="Airfield",IsAirfield=true};
        var unit=new Game.Units.UnitData {Owner=human,Name="Spent aircraft",IsAviation=true,HitPointsMax=5,HitPointsCurrent=4,MoveMax=3};
        unit.RestoreMovementSpent(7);army.Members.Add(unit);army.MarkActivated();
        using(MatchRestoreScope.Begin())ArmyRegistry.Register(army);
        AntiAirState.RecordPrompted(unit,army.Id,true);
        VisionSystem.RestoreState(new VisionState{CurrentViewerId="human",Players=new List<PlayerVisionState>{new PlayerVisionState{PlayerId="human",Visible=new List<HexCoord>{Home},Visited=new List<HexCoord>{Home},EverSeen=new List<HexCoord>{Home}}}},id=>id=="human"?human:ai);
        OperationContinuationWindow.HoldMobilization(ai,6);
        var map=Map(config,layout);SandstormState.Initialize(new MatchWeatherConditions(MatchWeatherProfile.Clear,5),map);SandstormState.AdvanceRound(map,7);var selection=IntegrationNative.New<HexSelectionController>();Set(selection,"map",map);Set(selection,"gameConfig",config);
        var turns=Turns(config,selection);
        turns.ResumeGame(new GameTurnState{Round=7,PlayerOrder=new[]{"ai","eliminated","human"},CurrentPlayerIndex=2,Completed=new[]{new PlayerTurnCount{PlayerId="ai",CompletedTurns=7},new PlayerTurnCount{PlayerId="eliminated",CompletedTurns=6},new PlayerTurnCount{PlayerId="human",CompletedTurns=6}},GreetingsShown=new[]{"human"},PendingMessages=Array.Empty<PlayerTurnMessages>()});
        Check(turns.CanSaveMatch(out string reason),reason);
        int armyId=army.Id,unitId=unit.RuntimeId,cardId=human.Hand.Hand.Single().RuntimeId;
        var identity=MatchIdentityState.Capture();
        var bytes=MatchSaveCodec.Capture(config,map,turns,selection);SameIds(identity);
        var legacyEnvelope = MatchSaveCodec.ReadEnvelope(bytes);
        var newPayload = MatchSaveJson.Deserialize<MatchSaveDataWithGrowth>(legacyEnvelope.payload);
        legacyEnvelope.schemaHash = MatchSaveSchema.LegacyV2Hash;
        legacyEnvelope.payload = MatchSaveJson.Serialize<MatchSaveData>(newPayload);
        legacyEnvelope.payloadSha256 = MatchSaveCodec.Sha256(legacyEnvelope.payload);
        var legacyBytes = System.Text.Encoding.UTF8.GetBytes(MatchSaveJson.Serialize(legacyEnvelope));
        Check(MatchSaveCodec.Decode(legacyBytes, config).Turn.Round == 7, "original v2 payload is no longer readable");
        SameIds(identity);
        checks++;
        Console.WriteLine("PASS original v2 and growth payloads use independent strict schemas");
        var store=new MatchSaveStore(directory);store.Save(3,bytes);
        Check(File.ReadAllBytes(Path.Combine(directory,"slot-3.json")).SequenceEqual(bytes),"actual slot bytes differ");
        Check(store.Slots().SequenceEqual(new[]{3}),"slot roster");checks++;Console.WriteLine("PASS actual Capture / strict transport / atomic slot write");
        var oldHuman=human;var oldHand=human.Hand;var oldArmy=army;
        for(int iteration=0;iteration<2;iteration++)
        {
            identity=MatchIdentityState.Capture();
            var source=store.Load(3,data=>MatchSaveCodec.Decode(data,config),out string notice);SameIds(identity);
            Check(notice==null && ReferenceEquals(GameSession.FirstHuman,human),"read modified current session");
            Check(!ReferenceEquals(source.Players.Single(p=>p.IsHuman),human),"decoded player aliases current graph");
            int transitions=0;
            new MatchSaveApplication(directory,config,map,turns,selection,scene=>{Check(scene==SceneNames.Game,"wrong scene");transitions++;}).Load(3);
            source=GameSession.PendingRestore;Check(transitions==1&&source!=null,"load request/transition mismatch");
            var incoming=Map(config,source.Map);var incomingSelection=IntegrationNative.New<HexSelectionController>();Set(incomingSelection,"map",incoming);Set(incomingSelection,"gameConfig",config);
            var incomingTurns=Turns(config,incomingSelection);
            var setup=IntegrationNative.New<CitadelSetupController>();Set(setup,"map",incoming);Set(setup,"gameConfig",config);Set(setup,"turnController",incomingTurns);Set(setup,"hexSelectionController",incomingSelection);
            Invoke(setup,"Awake");Check(!ArmyRegistry.IsRegistered(army),"scene reset retained outgoing graph");
            int starts=0,changes=0;incomingTurns.TurnStarted+=_=>starts++;source.Players.Single(p=>p.IsHuman).Hand.HandChanged+=()=>changes++;
            Check(setup.TryRestorePreparedMatch(),GameSession.SetupError);
            human=GameSession.FirstHuman;army=ArmyRegistry.AllAt(Home).Single();unit=army.Members.Single();
            Check(GameSession.PendingRestore==null && GameSession.MatchId=="full-file-match","restore completion identity");
            Check(incomingTurns.CurrentTurnOrder.Select(p=>p.PlayerId).SequenceEqual(new[]{"ai","eliminated","human"}) && GameSession.Players.Single(p=>p.PlayerId=="eliminated").IsEliminated,"same-round eliminated order slot changed");
            var restoredAi=GameSession.Players.Single(p=>p.PlayerId=="ai");
            Check(OperationContinuationWindow.IsMobilizationHeld(restoredAi,8) && !OperationContinuationWindow.IsMobilizationHeld(restoredAi,9),"AI continuation clock or canonical owner lost");
            Check(incomingTurns.TurnNumber==7 && incomingTurns.CurrentPlayer==human && incomingTurns.CompletedTurnsFor(human)==6,"round/order/clock mismatch");
            Check(starts==0 && changes==0,"restore started/refilled/dealt another turn");
            Check(!ReferenceEquals(human,oldHuman) && !ReferenceEquals(human.Hand,oldHand) && !ReferenceEquals(army,oldArmy),"load retained outgoing graph objects");
            Check(army.Id==armyId && unit.RuntimeId==unitId && human.Hand.Hand.Single().RuntimeId==cardId,"persistent identity mismatch");
            Check(ReferenceEquals(army.Owner,human) && ReferenceEquals(unit.Owner,human),"noncanonical owner");
            Check(unit.MovementSpent==7 && unit.PermanentMoveMax==3 && army.HasActivatedThisTurn && !army.RequiresActivationCharge(unit),"spent movement/activation lost");
            Check(!AntiAirState.CanReact(unit,armyId+100),"spent AA refilled");
            Check(PlayerRootRegistry.FindFor(human).ActionPoints==3 && PlayerRootRegistry.FindFor(human).GetResource(ResourceType.Tech)==11,"income/AP applied again");
            Check(human.Hand.RemainingDeckCount==2 && human.Hand.Hand.Count==1,"deck reordered/refilled");
            Check(incomingTurns.CanSaveMatch(out reason),reason);checks++;Console.WriteLine("PASS full file Decode / stage / scene transaction / ResumeGame / continuation rollback "+iteration);
            PlayerRootRegistry.FindFor(human).SpendActionPoints(1);PlayerRootRegistry.FindFor(human).AddResource(ResourceType.Tech,99);
            human.Hand.RemoveCard(human.Hand.Hand.Single());unit.RestoreMovementSpent(0);
            OperationContinuationWindow.HoldMobilization(restoredAi,99);
            oldHuman=human;oldHand=human.Hand;oldArmy=army;
            turns=incomingTurns;selection=incomingSelection;map=incoming;
        }
        Check(File.ReadAllBytes(Path.Combine(directory,"slot-3.json")).SequenceEqual(bytes),"live continuation rewrote immutable saved file");
        // A valid file can become unavailable because the durable campaign moved on.
        // This is not corruption and must not silently restore a different backup match.
        var staleEnvelope=MatchSaveJson.Deserialize<MatchSaveEnvelope>(System.Text.Encoding.UTF8.GetString(bytes));
        var staleData=MatchSaveJson.Deserialize<MatchSaveDataWithGrowth>(staleEnvelope.payload);
        staleData.hasCampaign=true;
        staleData.campaign=new MatchCampaignData {campaignId="old-campaign",operationId="old-operation",matchId=staleData.matchId,selectedHumanDeckId="old-deck"};
        staleEnvelope.payload=MatchSaveJson.Serialize(staleData);staleEnvelope.payloadSha256=MatchSaveCodec.Sha256(staleEnvelope.payload);
        var staleBytes=System.Text.Encoding.UTF8.GetBytes(MatchSaveJson.Serialize(staleEnvelope));
        store.Save(12,bytes);store.Save(12,staleBytes);
        bool unavailable=false;var beforePlayers=GameSession.Players;identity=MatchIdentityState.Capture();
        try {store.Load(12,b=>MatchSaveCodec.Decode(b,config),out _);} catch(NotSupportedException) {unavailable=true;}
        Check(unavailable,"stale campaign silently loaded a backup match");
        Check(File.ReadAllBytes(Path.Combine(directory,"slot-12.json")).SequenceEqual(staleBytes),"stale primary quarantined as corrupt");
        Check(File.ReadAllBytes(Path.Combine(directory,"slot-12.json.bak")).SequenceEqual(bytes),"stale rejection modified backup");
        Check(ReferenceEquals(GameSession.Players,beforePlayers)&&GameSession.PendingRestore==null,"stale rejection replaced session");SameIds(identity);
        checks++;Console.WriteLine("PASS stale campaign rejection preserves primary, backup and current match");
        var incompatible = MatchSaveJson.Deserialize<MatchSaveEnvelope>(System.Text.Encoding.UTF8.GetString(bytes));
        incompatible.schemaHash = new string('c', 64);
        var obsoleteBytes = System.Text.Encoding.UTF8.GetBytes(MatchSaveJson.Serialize(incompatible));
        store.Save(13, bytes);
        store.Save(13, obsoleteBytes);
        bool rejectedStructure = false;
        try { store.Load(13, b => MatchSaveCodec.Decode(b, config), out _); }
        catch (NotSupportedException) { rejectedStructure = true; }
        Check(rejectedStructure, "incompatible structure silently loaded a backup match");
        Check(File.ReadAllBytes(Path.Combine(directory, "slot-13.json")).SequenceEqual(obsoleteBytes),
            "incompatible primary quarantined as corrupt");
        Check(File.ReadAllBytes(Path.Combine(directory, "slot-13.json.bak")).SequenceEqual(bytes),
            "incompatible structure damaged the backup");
        Check(ReferenceEquals(GameSession.Players, beforePlayers) && GameSession.PendingRestore == null,
            "incompatible structure changed the current match");
        SameIds(identity);
        checks++; Console.WriteLine("PASS obsolete structural hash preserves primary, backup and current match");
        foreach(string damage in new[]{"duplicate unit","dangling member","missing card","future version","wrong content","outside map","checksum","truncated","missing human loadout","missing human quota","missing human economy","missing AI economy","pending blueprint","missing living order","only one living player","quota mismatch","loadout faction mismatch","missing current viewer","wrong current viewer","overflow geometry"})
        {
            var envelope=MatchSaveJson.Deserialize<MatchSaveEnvelope>(System.Text.Encoding.UTF8.GetString(bytes));
            var data=MatchSaveJson.Deserialize<MatchSaveDataWithGrowth>(envelope.payload);
            if(damage=="overflow geometry")data.map.OuterRadius=float.MaxValue;
            if(damage=="duplicate unit")data.world.units.Add(data.world.units[0]);
            if(damage=="dangling member")data.world.armies[0].members.Add(int.MaxValue-1);
            if(damage=="missing card")data.world.cards[0].definitionKey="missing";
            if(damage=="future version")envelope.version++;
            if(damage=="missing current viewer")data.presentation.CurrentViewerId=null;
            if(damage=="wrong current viewer") {data.presentation.CurrentViewerId="ai"; data.presentation.Vision.Add(new MatchVisionData {PlayerId="ai"});}
            if(damage=="wrong content")envelope.schemaHash=new string('b',64);
            if(damage=="outside map")data.world.armies[0].q=10;
            if(damage=="missing living order") { data.turn.PlayerOrder=new[]{"eliminated","human"};data.turn.CurrentPlayerIndex=1; }
            if(damage=="only one living player") data.world.players.Single(p=>p.id=="ai").eliminated=true;
            if(damage=="missing human loadout")data.world.players.Single(p=>p.human).hasLoadout=false;
            if(damage=="missing human quota")data.world.players.Single(p=>p.human).hasQuota=false;
            if(damage=="missing human economy")data.world.players.Single(p=>p.human).hasEconomy=false;
            if(damage=="missing AI economy")data.world.players.Single(p=>p.id=="ai").hasEconomy=false;
            if(damage=="quota mismatch") data.world.players.Single(p=>p.human).quota.unlockedKeys.Add("file.unit");
            if(damage=="loadout faction mismatch") data.world.players.Single(p=>p.human).loadout.faction=Faction.Ashen;
            if(damage=="pending blueprint") { var quota=data.world.players.Single(p=>p.human).quota;quota.unlockedKeys.Add("file.unit");quota.pendingKeys.Add("file.unit"); }
            envelope.payload=MatchSaveJson.Serialize(data);envelope.payloadSha256=MatchSaveCodec.Sha256(envelope.payload);
            if(damage=="checksum")envelope.payloadSha256=new string('0',64);
            var damaged=System.Text.Encoding.UTF8.GetBytes(MatchSaveJson.Serialize(envelope));
            if(damage=="truncated")damaged=damaged.Take(damaged.Length/2).ToArray();
            store.Save(10,damaged); // no valid backup can mask a bad primary
            string backup=Path.Combine(directory,"slot-10.json.bak");if(File.Exists(backup))File.Delete(backup);
            var currentPlayers=GameSession.Players;identity=MatchIdentityState.Capture();bool rejected=false;
            int navigations=0;
            try{new MatchSaveApplication(directory,config,map,turns,selection,_=>navigations++).Load(10);}catch{rejected=true;}
            Check(navigations==0&&turns.CanSaveMatch(out _),"failed preflight stopped live turn");
            Check(rejected,"accepted "+damage);Check(ReferenceEquals(GameSession.Players,currentPlayers) && ArmyRegistry.IsRegistered(army) && GameSession.PendingRestore==null,"rejection replaced current session");SameIds(identity);checks++;Console.WriteLine("PASS reject "+damage+" before session and ID changes");
        }
        var slotsApp=new MatchSaveApplication(directory,config,map,turns,selection,_=>{});
        store.Save(21,bytes);store.Save(21,bytes);File.Delete(Path.Combine(directory,"slot-21.json"));
        var backupSlot=slotsApp.ListSlots().Single(s=>s.Id==21);
        Check(backupSlot.Occupied&&backupSlot.Notice!=null&&backupSlot.Error==null,"backup-only DTO lost metadata");
        slotsApp.Delete(21);Check(!slotsApp.Exists(21),"backup-only delete retained slot");
        checks++;Console.WriteLine("PASS backup-only application DTO/delete");
        var savedQuota=human.BlueprintQuota;
        human.BlueprintQuota=BlueprintQuota.FromState(new BlueprintQuotaState{unlockedKeys=new List<string>{"pending"},pendingKeys=new List<string>{"pending"}});
        Check(!turns.CanSaveMatch(out _),"pending model blueprint permitted capture");human.BlueprintQuota=savedQuota;
        checks++;Console.WriteLine("PASS model-owned blueprint blocks capture");
        var modal=IntegrationNative.New<Game.UI.ArmyViewerModalUI>();Set(modal,"_draggingCard",IntegrationNative.New<Game.UI.ArmyUnitCardUI>());
        Set(turns,"armyViewerModal",modal);Check(!turns.CanSaveMatch(out _),"hidden roster drag permitted capture");Set(turns,"armyViewerModal",null);
        checks++;Console.WriteLine("PASS hidden roster card operation blocks capture");
        var choice=IntegrationNative.New<Game.UI.EventChoicePopupUI>();
        choice.Show(army,new HexEventRegistry.Entry{Definition=new EventDefinition()},()=>{},()=>{});
        Set(turns,"eventChoicePopup",choice);Check(!turns.CanSaveMatch(out _),"hidden decision permitted capture");Set(turns,"eventChoicePopup",null);
        checks++;Console.WriteLine("PASS hidden decision blocks capture");
        var phaseTurns=Turns(config,selection);
        var dead=new PlayerSetupData {PlayerId="skipped",IsEliminated=true};
        var next=new PlayerSetupData {PlayerId="next-human",IsHuman=true};
        typeof(GameTurnController).GetProperty("CurrentTurnOrder").SetValue(phaseTurns,new List<PlayerSetupData>{human,dead,next});
        typeof(GameTurnController).GetProperty("CurrentPlayer").SetValue(phaseTurns,human);
        var clocks=(Dictionary<PlayerSetupData,long>)typeof(GameTurnController).GetField("_completedTurns",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(phaseTurns);
        clocks[human]=9;
        typeof(GameTurnController).GetMethod("BeginPlayerTurn",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(phaseTurns,new object[]{1});
        Check(phaseTurns.CompletedTurnsFor(human)==9,"eliminated slot ended outgoing player twice");
        Check(phaseTurns.CurrentPlayer==next,"eliminated slot did not advance");
        checks++;Console.WriteLine("PASS eliminated slot never repeats outgoing effects");
    }
}
