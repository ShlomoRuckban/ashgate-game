using Ashgate.BackendClient;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Items;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;
using Ashgate.Online.Characters;
using GameRarity = Ashgate.Combat.Items.Rarity;
using Rarity = Ashgate.BackendClient.Rarity;

namespace Ashgate.Online.Tests.Characters;

/// <summary>The character record (M8 plan, M8.2b): mapping a game server's reads to the game's state and back to the backend's write shapes.</summary>
public class CharacterRecordTests
{
    private const long Start = 1000;

    private static readonly Guid CharacterId = Guid.Parse("8a6f0d2e-1c3b-4f5a-9e7d-2b4c6d8e0f12");

    private static SkillData Skill(string id, SkillRole role = SkillRole.Normal, SkillSection section = SkillSection.Base, string? sequence = null,
        IReadOnlyList<SkillMilestone>? milestones = null, bool slottable = true)
    {
        var skill = new SkillData
        {
            Id = id, Role = role, Section = section, MpCost = 15, CooldownTicks = 240, Slottable = slottable,
            Sequence = sequence is null ? null : InputSequence.Parse(sequence),
            Frames = new AttackData
            {
                StartupTicks = 6, ActiveTicks = 4, RecoveryTicks = 20, ChainWindow = TickWindow.None, CancelWindow = new(10, 29),
                CancelledBy = AttackCancels.Dodge, LungeDistance = 0f, Damage = 0,
            },
            Hits = [new SkillHit { Window = new(6, 9), Damage = 10, Kind = AttackKind.Basic, HitStopTicks = 4, KnockbackDistance = 0.3f, KnockbackTicks = 6 }],
            Milestones = milestones ?? [],
        }.Sanitized(out var problems);
        Assert.Empty(problems);
        return skill;
    }

    private static readonly SkillMilestone[] Picks =
    [
        new() { Rank = 3, Options = [new() { Id = "wide", HitboxScale = 1.5f }, new() { Id = "fast", CooldownTicks = -30 }] },
    ];

    private static readonly IReadOnlyList<SkillData> Skills =
    [
        Skill("warrior.rise", SkillRole.BasicSet, sequence: "S+L", milestones: Picks),
        Skill("warrior.bulwark", SkillRole.BasicSet, sequence: "S+R"),
        Skill("warrior.cut", milestones: Picks),
        Skill("warrior.wall", section: SkillSection.BranchA),
        Skill("warrior.side", slottable: false),
    ];

    private static readonly SkillTreeData Tree = new()
    {
        Entries =
        [
            new() { SkillId = "warrior.rise" },
            new() { SkillId = "warrior.bulwark" },
            new() { SkillId = "warrior.cut", RequiredLevel = 3 },
            new() { SkillId = "warrior.wall", RequiredLevel = 10 },
            new() { SkillId = "warrior.side" },
        ],
    };

    private static CharacterRules Rules => new(new LevelTuning(), new Dictionary<CharacterClass, ClassRules> { [CharacterClass.Warrior] = new(Tree, Skills) });

    private static ItemData Sword => new()
    {
        Id = "gear.test_sword", Name = "Test Sword", Kind = ItemKind.Gear, Slot = "weapon",
        Stats = [new ItemStats { SkillDamagePercent = 2 }], StatsPerLevel = new ItemStats { MaxMp = 1 },
    };

    private static ItemData Ore => new() { Id = "material.test_ore", Name = "Test Ore", Kind = ItemKind.Material, Rarity = GameRarity.Uncommon };

    private static ItemData Rune => new()
    {
        Id = "rune.test_rune", Name = "Test Rune", Kind = ItemKind.Rune,
        Rune = new RuneData { SkillId = "warrior.cut", SetId = "set.test", Stats = [new ItemStats { SkillCooldownCutPercent = 5 }] },
    };

    private static ItemSession NewSession()
    {
        ulong seed = 50;
        var session = new ItemSession(new ItemCatalog([Sword, Ore, Rune]), () => ++seed);
        session.StartIds(Start);
        return session;
    }

    private static ItemState Item(long id, string definition, Rarity rarity, int level = 0, int count = 1) => new(id, definition, rarity, level, count);

    private static CharacterResponse Character(int level = 10, long xp = 123, long currency = 987_654_321, uint version = 7) =>
        new(CharacterId, "Tester", CharacterClass.Warrior, "BranchA", level, xp, currency, DateTimeOffset.Parse("2026-12-01T10:00:00Z"), version);

    private static SkillStateResponse FullSkills(uint version = 7) => new(
        AdvancedBranch.BranchA,
        [
            new LearnedSkillState("warrior.bulwark", 1, []),
            new LearnedSkillState("warrior.cut", 4, ["fast"]),
            new LearnedSkillState("warrior.rise", 3, ["wide"]),
            new LearnedSkillState("warrior.wall", 2, []),
        ],
        [new SkillbarSlot(1, "warrior.cut"), new SkillbarSlot(4, "warrior.wall")],
        version);

    private static ItemStateResponse FullItems(uint version = 7) => new(
        [
            new InventorySlotState(0, Item(10, Ore.Id, Rarity.Uncommon, count: 42)),
            new InventorySlotState(5, Item(11, Sword.Id, Rarity.Epic, level: 7)),
            new InventorySlotState(39, Item(12, Rune.Id, Rarity.Rare)),
        ],
        [new EquipmentSlotState("weapon", Item(20, Sword.Id, Rarity.Mythic, level: 10))],
        [new RuneBoardSlotState(3, Item(30, Rune.Id, Rarity.Mythic))],
        [
            new ChestState([new ChestItemState(Ore.Id, Rarity.Uncommon, 3), new ChestItemState(Sword.Id, Rarity.Rare, 1)]),
            new ChestState([new ChestItemState(Rune.Id, Rarity.Epic, 1)]),
        ],
        new RngState(0x8000_0000_0000_0001, 0xFFFF_FFFF_FFFF_FFFF, 3, 0),
        version);

    private static CharacterRecord Load(CharacterReads reads, ItemSession session, long playerId = 1, List<string>? log = null)
    {
        Assert.True(CharacterRecord.TryLoad(reads, Rules, session, playerId, (log ?? []).Add, out var record, out var problem), problem);
        return record;
    }

    private static void SameSkills(SkillStateResponse stored, SkillStateRequest write)
    {
        Assert.Equal(stored.AdvancedClass, write.AdvancedClass);
        static string Line(LearnedSkillState s) => $"{s.SkillId} {s.Rank} {string.Join(",", s.Modifiers.Order(StringComparer.Ordinal))}";
        Assert.Equal(stored.Skills.Select(Line).Order(StringComparer.Ordinal), write.Skills.Select(Line).Order(StringComparer.Ordinal));
        Assert.Equal(stored.Skillbar.OrderBy(s => s.Slot), write.Skillbar.OrderBy(s => s.Slot));
    }

    private static void SameItems(ItemStateResponse stored, ItemStateRequest write)
    {
        Assert.Equal(stored.Inventory.OrderBy(s => s.Slot), write.Inventory.OrderBy(s => s.Slot));
        Assert.Equal(stored.Equipment.OrderBy(s => s.Slot, StringComparer.Ordinal), write.Equipment.OrderBy(s => s.Slot, StringComparer.Ordinal));
        Assert.Equal(stored.RuneBoard.OrderBy(s => s.Slot), write.RuneBoard.OrderBy(s => s.Slot));
        Assert.Equal(stored.PendingChests.Count, write.PendingChests.Count);
        for (var i = 0; i < stored.PendingChests.Count; i++) Assert.Equal(stored.PendingChests[i].Contents, write.PendingChests[i].Contents);
        Assert.Equal(stored.EnhancementRng, write.EnhancementRng);
    }

    /// <summary>A write as the backend would answer a read of it afterwards.</summary>
    private static CharacterReads Stored(CharacterRecord record, CharacterResponse before, uint version)
    {
        var progress = record.ProgressWrite(version);
        var skills = record.SkillWrite(version);
        var items = record.ItemWrite(version);
        return new CharacterReads(
            before with { Level = progress.Level, Xp = progress.Xp, Currency = progress.Currency, Version = version },
            new SkillStateResponse(skills.AdvancedClass, skills.Skills, skills.Skillbar, version),
            new ItemStateResponse(items.Inventory, items.Equipment, items.RuneBoard, items.PendingChests, items.EnhancementRng, version));
    }

    [Fact]
    public void A_full_record_maps_to_the_write_shapes_and_back_unchanged()
    {
        var reads = new CharacterReads(Character(), FullSkills(), FullItems());
        var log = new List<string>();
        var record = Load(reads, NewSession(), log: log);

        Assert.Empty(log);
        Assert.Equal(10, record.Progress.Level);
        Assert.Equal(123, record.Progress.Exp);
        Assert.Equal(SkillSection.BranchA, record.Tree.Branch);
        Assert.Equal(4, record.Tree.Find("warrior.cut")!.Rank);
        Assert.Equal("warrior.wall", record.Skillbar.SkillAt(4));
        Assert.Equal(10, record.Items.Equipment.Level);
        Assert.Equal(10, record.Items.RuneBoard.Level);
        Assert.Equal(ItemStats.None with { SkillDamagePercent = 2, MaxMp = 10 }, record.Items.Equipment.Effects);

        var progress = record.ProgressWrite(7);
        Assert.Equal(new ProgressRequest(10, 123, 987_654_321, 7), progress);
        SameSkills(reads.Skills, record.SkillWrite(7));
        SameItems(reads.Items, record.ItemWrite(7));

        var again = Load(Stored(record, reads.Character, 8), NewSession());
        Assert.Equal(new ProgressRequest(10, 123, 987_654_321, 8), again.ProgressWrite(8));
        SameSkills(reads.Skills, again.SkillWrite(8));
        SameItems(reads.Items, again.ItemWrite(8));
    }

    [Fact]
    public void The_currency_read_is_written_back_unchanged()
    {
        var record = Load(new CharacterReads(Character(level: 1, xp: 0, currency: long.MaxValue), new SkillStateResponse(null, [], [], 7), FullItems()), NewSession());
        record.Progress.AddExp(1_000);
        Assert.Equal(long.MaxValue, record.ProgressWrite(9).Currency);
        Assert.Equal(record.Progress.Level, record.ProgressWrite(9).Level);
    }

    [Fact]
    public void A_new_character_gets_the_basic_set_an_empty_bar_and_a_seeded_generator()
    {
        var log = new List<string>();
        var reads = new CharacterReads(Character(level: 1, xp: 0, currency: 0), new SkillStateResponse(null, [], [], 7), new ItemStateResponse([], [], [], [], null, 7));
        var record = Load(reads, NewSession(), log: log);

        Assert.Equal(["warrior.bulwark", "warrior.rise"], record.Tree.Learned.Select(l => l.SkillId).Order(StringComparer.Ordinal));
        Assert.All(Enumerable.Range(1, Skillbar.SlotCount), slot => Assert.Null(record.Skillbar.SkillAt(slot)));
        var skills = record.SkillWrite(7);
        Assert.Null(skills.AdvancedClass);
        Assert.Equal(["warrior.bulwark 1", "warrior.rise 1"], skills.Skills.Select(s => $"{s.SkillId} {s.Rank}"));
        Assert.Empty(skills.Skillbar);

        var items = record.ItemWrite(7);
        Assert.Empty(items.Inventory);
        var rng = items.EnhancementRng;
        Assert.True(new[] { rng.S0, rng.S1, rng.S2, rng.S3 }.Count(w => w != 0) >= 2);
        Assert.Equal([$"character {CharacterId}: player 1: no stored enhancement generator; seeded a new one"], log);
    }

    [Fact]
    public void Stored_skills_and_skillbar_slots_the_data_cant_use_are_kept_and_written_back()
    {
        var stored = new SkillStateResponse(
            null,
            [new LearnedSkillState("warrior.gone", 2, ["old"]), new LearnedSkillState("warrior.wall", 1, []), new LearnedSkillState("warrior.cut", 2, [])],
            [new SkillbarSlot(2, "warrior.gone"), new SkillbarSlot(3, "warrior.wall"), new SkillbarSlot(5, "warrior.cut")],
            7);
        var log = new List<string>();
        var record = Load(new CharacterReads(Character(level: 9), stored, FullItems()), NewSession(), log: log);

        Assert.Equal(["warrior.gone", "warrior.wall"], record.KeptSkills.Select(s => s.SkillId));
        Assert.Equal([2, 3], record.KeptSkillbar.Select(s => s.Slot));
        Assert.Equal(4, log.Count);
        Assert.False(record.Tree.IsLearned("warrior.wall"));
        Assert.Equal("warrior.cut", record.Skillbar.SkillAt(5));

        var write = record.SkillWrite(7);
        Assert.Contains(write.Skills, s => s.SkillId == "warrior.gone" && s.Rank == 2 && s.Modifiers.SequenceEqual(["old"]));
        Assert.Contains(write.Skills, s => s.SkillId == "warrior.wall" && s.Rank == 1);
        Assert.Equal([new SkillbarSlot(2, "warrior.gone"), new SkillbarSlot(3, "warrior.wall"), new SkillbarSlot(5, "warrior.cut")], write.Skillbar);

        // A slot the player fills again takes the place of the kept one.
        Assert.Equal(SkillbarResult.Done, record.Skillbar.Assign(2, "warrior.rise"));
        Assert.Equal([new SkillbarSlot(2, "warrior.rise"), new SkillbarSlot(3, "warrior.wall"), new SkillbarSlot(5, "warrior.cut")], record.SkillWrite(7).Skillbar);
    }

    [Fact]
    public void A_branch_stored_below_the_advanced_level_is_cleared_and_its_skills_refunded()
    {
        var log = new List<string>();
        var record = Load(new CharacterReads(Character(level: 9), FullSkills(), FullItems()), NewSession(), log: log);

        Assert.Null(record.Tree.Branch);
        Assert.False(record.Tree.IsLearned("warrior.wall"));
        Assert.Contains(log, l => l.Contains("stored branch BranchA at level 9"));
        // Like a level-down: the branch skill goes with its points, so nothing holds them back.
        Assert.Equal(0, record.Tree.ReservedPoints);
        Assert.DoesNotContain(record.KeptSkills, s => s.SkillId == "warrior.wall");
        var write = record.SkillWrite(7);
        // The backend refuses a branch below level 10.
        Assert.Null(write.AdvancedClass);
        Assert.DoesNotContain(write.Skills, s => s.SkillId == "warrior.wall");
    }

    [Fact]
    public void A_stored_skill_the_data_no_longer_has_keeps_holding_its_points()
    {
        var stored = new SkillStateResponse(null, [new LearnedSkillState("warrior.retired", 3, [])], [], 7);
        var record = Load(new CharacterReads(Character(level: 5), stored, FullItems()), NewSession());

        // A data change could bring the skill back at its stored rank, so its points stay held.
        Assert.Equal(3, record.Tree.ReservedPoints);
        Assert.Contains(record.SkillWrite(7).Skills, s => s.SkillId == "warrior.retired" && s.Rank == 3);
    }

    [Fact]
    public void A_stored_skill_above_the_level_is_kept_as_stored_and_holds_back_its_stored_ranks_points()
    {
        var stored = new SkillStateResponse(null, [new LearnedSkillState("warrior.cut", 2, [])], [new SkillbarSlot(1, "warrior.cut")], 7);
        var log = new List<string>();
        var record = Load(new CharacterReads(Character(level: 2), stored, FullItems()), NewSession(), log: log);

        Assert.False(record.Tree.IsLearned("warrior.cut"));
        Assert.Equal(0, record.Tree.PointsSpent);
        Assert.Contains(log, l => l.Contains("needs level 3, above level 2"));
        // Its two stored ranks' points are held back, not refunded, until the player changes the skill.
        Assert.Equal(2, record.Tree.ReservedPoints);
        var write = record.SkillWrite(7);
        Assert.Contains(write.Skills, s => s.SkillId == "warrior.cut" && s.Rank == 2);
        Assert.Equal([new SkillbarSlot(1, "warrior.cut")], write.Skillbar);
    }

    [Fact]
    public void Reaching_the_level_in_the_session_learns_the_kept_skill_as_stored_with_its_slot_and_writes_it_once()
    {
        var stored = new SkillStateResponse(null, [new LearnedSkillState("warrior.cut", 2, [])], [new SkillbarSlot(1, "warrior.cut")], 7);
        var session = NewSession();
        var record = Load(new CharacterReads(Character(level: 2), stored, FullItems()), session);
        var player = new Ashgate.Online.Requests.ServerPlayer(record.Items, record.Progress, record.Tree, record.Skillbar, session.EnhancementOf(record.PlayerId));

        Assert.True(player.SetLevel(3, 0));

        Assert.Equal(2, record.Tree.Find("warrior.cut")?.Rank);
        Assert.Equal(0, record.Tree.ReservedPoints);
        Assert.Empty(record.KeptSkills);
        Assert.Equal("warrior.cut", record.Skillbar.SkillAt(1));
        var write = record.SkillWrite(7);
        Assert.Single(write.Skills, s => s.SkillId == "warrior.cut" && s.Rank == 2);
        Assert.Equal([new SkillbarSlot(1, "warrior.cut")], write.Skillbar);

        // The row is the tree's now: a reset refunds it like any learned skill, and nothing brings the stored row back.
        Assert.Equal(SkillTreeResult.Done, record.Tree.Reset(false, out _));
        Assert.DoesNotContain(record.SkillWrite(7).Skills, s => s.SkillId == "warrior.cut");
    }

    [Fact]
    public void Restored_skills_costing_more_points_than_the_level_earns_are_kept_with_a_line()
    {
        var stored = new SkillStateResponse(null, [new LearnedSkillState("warrior.cut", 5, ["wide"])], [], 7);
        var log = new List<string>();
        var record = Load(new CharacterReads(Character(level: 3), stored, FullItems()), NewSession(), log: log);

        Assert.Equal(5, record.Tree.Find("warrior.cut")!.Rank);
        Assert.True(record.Tree.PointsSpent > record.Progress.SkillPointsEarned);
        Assert.Contains(log, l => l.Contains("above the") && l.Contains("level 3 earns"));
    }

    [Fact]
    public void A_refused_basic_set_skill_is_written_back_as_stored_until_the_player_changes_it()
    {
        // Rank 9 is past the data's max rank of 5: refused, while the tree learns the basic-set skill at rank 1 anyway.
        var stored = new SkillStateResponse(null, [new LearnedSkillState("warrior.rise", 9, ["wide"])], [new SkillbarSlot(1, "warrior.rise")], 7);
        var log = new List<string>();
        var record = Load(new CharacterReads(Character(level: 9), stored, FullItems()), NewSession(), log: log);

        Assert.Equal(1, record.Tree.Find("warrior.rise")!.Rank);
        Assert.Contains(log, l => l.Contains("rank 9 must be 1 to 5") && l.Contains("kept as stored"));
        var write = record.SkillWrite(7);
        Assert.Equal(["warrior.bulwark 1 ", "warrior.rise 9 wide"], write.Skills.Select(s => $"{s.SkillId} {s.Rank} {string.Join(",", s.Modifiers)}"));
        Assert.Equal([new SkillbarSlot(1, "warrior.rise")], write.Skillbar);

        // A second load of that write keeps it the same way.
        var again = Load(Stored(record, Character(level: 9), 8), NewSession());
        Assert.Contains(again.SkillWrite(8).Skills, s => s is { SkillId: "warrior.rise", Rank: 9 } && s.Modifiers.SequenceEqual(["wide"]));

        // Once the player ranks it up, the live skill is written instead.
        Assert.Equal(SkillTreeResult.Done, record.Tree.RankUp("warrior.rise", 9, 100));
        Assert.Contains(record.SkillWrite(9).Skills, s => s is { SkillId: "warrior.rise", Rank: 2 } && s.Modifiers.Count == 0);
    }

    [Fact]
    public void A_kept_skillbar_slot_is_not_brought_back_once_its_skill_is_learned_again()
    {
        var stored = new SkillStateResponse(null, [new LearnedSkillState("warrior.cut", 2, ["gone"])], [new SkillbarSlot(5, "warrior.cut")], 7);
        var record = Load(new CharacterReads(Character(level: 9), stored, FullItems()), NewSession());
        Assert.Equal([new SkillbarSlot(5, "warrior.cut")], record.SkillWrite(7).Skillbar);

        Assert.Equal(SkillTreeResult.Done, record.Tree.Unlock("warrior.cut", 9, 100));
        var write = record.SkillWrite(8);
        Assert.Contains(write.Skills, s => s is { SkillId: "warrior.cut", Rank: 1 });
        Assert.Empty(write.Skillbar);
    }

    [Fact]
    public void A_kept_skillbar_slot_of_a_learned_skill_the_data_wont_slot_is_written_back_while_the_slot_is_empty()
    {
        var stored = new SkillStateResponse(null, [new LearnedSkillState("warrior.side", 1, [])], [new SkillbarSlot(6, "warrior.side")], 7);
        var log = new List<string>();
        var record = Load(new CharacterReads(Character(level: 9), stored, FullItems()), NewSession(), log: log);

        Assert.True(record.Tree.IsLearned("warrior.side"));
        Assert.Contains(log, l => l.Contains("slot 6 ('warrior.side') can't be filled: NotSlottable; kept as stored"));
        Assert.Equal([new SkillbarSlot(6, "warrior.side")], record.SkillWrite(7).Skillbar);
        Assert.Equal([new SkillbarSlot(6, "warrior.side")], Load(Stored(record, Character(level: 9), 8), NewSession()).SkillWrite(8).Skillbar);

        // The player's own pick for that slot takes its place.
        Assert.Equal(SkillbarResult.Done, record.Skillbar.Assign(6, "warrior.rise"));
        Assert.Equal([new SkillbarSlot(6, "warrior.rise")], record.SkillWrite(9).Skillbar);
    }

    [Fact]
    public void A_kept_skill_the_player_learned_over_stays_dropped_after_a_reset()
    {
        // Rank 9 is past the data's max rank of 5: kept as stored.
        var stored = new SkillStateResponse(null, [new LearnedSkillState("warrior.cut", 9, [])], [], 7);
        var record = Load(new CharacterReads(Character(level: 9), stored, FullItems()), NewSession());
        Assert.Contains(record.SkillWrite(7).Skills, s => s is { SkillId: "warrior.cut", Rank: 9 });

        Assert.Equal(SkillTreeResult.Done, record.Tree.Unlock("warrior.cut", 9, 100));
        Assert.Equal(SkillTreeResult.Done, record.Tree.RankUp("warrior.cut", 9, 100));
        Assert.Equal(SkillTreeResult.Done, record.Tree.Reset(runActive: false, out _));
        Assert.DoesNotContain(record.SkillWrite(8).Skills, s => s.SkillId == "warrior.cut");
        Assert.Empty(record.KeptSkills);
    }

    [Fact]
    public void A_kept_basic_set_row_the_player_ranked_over_stays_dropped_after_a_reset()
    {
        var stored = new SkillStateResponse(null, [new LearnedSkillState("warrior.rise", 9, ["wide"])], [], 7);
        var record = Load(new CharacterReads(Character(level: 9), stored, FullItems()), NewSession());

        Assert.Equal(SkillTreeResult.Done, record.Tree.RankUp("warrior.rise", 9, 100));
        Assert.Equal(SkillTreeResult.Done, record.Tree.Reset(runActive: false, out _));
        var rise = Assert.Single(record.SkillWrite(8).Skills, s => s.SkillId == "warrior.rise");
        Assert.Equal(1, rise.Rank);
        Assert.Empty(rise.Modifiers);
    }

    [Fact]
    public void A_kept_skillbar_slot_the_player_filled_stays_dropped_after_the_slot_is_cleared()
    {
        var stored = new SkillStateResponse(null, [new LearnedSkillState("warrior.gone", 2, [])], [new SkillbarSlot(2, "warrior.gone")], 7);
        var record = Load(new CharacterReads(Character(level: 9), stored, FullItems()), NewSession());
        Assert.Equal([new SkillbarSlot(2, "warrior.gone")], record.SkillWrite(7).Skillbar);

        Assert.Equal(SkillbarResult.Done, record.Skillbar.Assign(2, "warrior.rise"));
        Assert.True(record.Skillbar.Clear(2));
        Assert.Empty(record.SkillWrite(8).Skillbar);
        Assert.Empty(record.KeptSkillbar);
    }

    [Fact]
    public void An_unusable_item_is_written_back_unchanged()
    {
        var items = FullItems() with
        {
            Inventory = [new InventorySlotState(2, Item(15, "gear.gone", Rarity.Rare, level: 3)), new InventorySlotState(3, Item(16, Ore.Id, Rarity.Common, count: 120))],
        };
        var log = new List<string>();
        var record = Load(new CharacterReads(Character(), FullSkills(), items), NewSession(), log: log);
        Assert.Equal(2, log.Count);
        Assert.True(record.Items.Inventory.IsUnusable(2));
        Assert.True(record.Items.Inventory.IsUnusable(3));
        SameItems(items, record.ItemWrite(7));
    }

    [Fact]
    public void Reads_from_different_versions_are_refused_with_nothing_loaded()
    {
        var session = NewSession();
        Assert.False(CharacterRecord.TryLoad(new CharacterReads(Character(version: 7), FullSkills(8), FullItems()), Rules, session, 1, null, out var record, out var problem));
        Assert.Null(record);
        Assert.Contains("versions 7, 8 and 7", problem);
        Assert.Empty(session.Players);
    }

    [Fact]
    public void A_class_without_rules_or_an_item_shape_no_save_can_have_is_refused_with_nothing_loaded()
    {
        var session = NewSession();
        var noRules = Rules with { Classes = new Dictionary<CharacterClass, ClassRules>() };
        Assert.False(CharacterRecord.TryLoad(new CharacterReads(Character(), FullSkills(), FullItems()), noRules, session, 1, null, out _, out var problem));
        Assert.Contains("no skill data for class Warrior", problem);

        var blanked = FullItems() with { PendingChests = [new ChestState([])], EnhancementRng = null };
        Assert.False(CharacterRecord.TryLoad(new CharacterReads(Character(), FullSkills(), blanked), Rules, session, 1, null, out _, out problem));
        Assert.Contains("pending chest 0 has no rows", problem);
        Assert.Empty(session.Players);
    }

    [Fact]
    public void Stored_EXP_past_the_next_level_carries_over_as_levels_with_a_line()
    {
        var log = new List<string>();
        var tuning = new LevelTuning();
        var record = Load(new CharacterReads(Character(level: 1, xp: tuning.ExpToReach(2) + 5), new SkillStateResponse(null, [], [], 7), FullItems()), NewSession(), log: log);
        Assert.Equal(2, record.Progress.Level);
        Assert.Equal(5, record.Progress.Exp);
        Assert.Contains(log, l => l.Contains("reads as level 2 with 5 EXP"));
    }

    [Fact]
    public void The_games_rarities_and_the_backends_map_one_to_one_by_name_and_order()
    {
        var game = Enum.GetValues<GameRarity>();
        var backend = Enum.GetValues<Rarity>();
        Assert.Equal(game.Length, backend.Length);
        foreach (var rarity in game)
        {
            var mapped = ItemStateMapping.ToBackend(rarity);
            Assert.Equal(rarity.ToString(), mapped.ToString());
            Assert.Equal((int)rarity, (int)mapped);
            Assert.Equal(rarity, ItemStateMapping.ToGame(mapped));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => ItemStateMapping.ToBackend((GameRarity)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => ItemStateMapping.ToGame((Rarity)99));
    }

    // A store that builds its answers by hand (the in-memory one) can hand over holes; the load refuses them instead of throwing.
    public static TheoryData<string> Holes => ["skills", "modifiers", "skillbar", "inventory", "item", "rarity", "equipment slot", "chest", "chest row"];

    [Theory]
    [MemberData(nameof(Holes))]
    public void A_read_with_a_missing_list_or_entry_is_refused_with_nothing_loaded(string hole)
    {
        var skills = FullSkills();
        var items = FullItems();
        var sword = items.Inventory[1];
        (skills, items) = hole switch
        {
            "skills" => (skills with { Skills = null! }, items),
            "modifiers" => (skills with { Skills = [new LearnedSkillState("warrior.cut", 2, null!)] }, items),
            "skillbar" => (skills with { Skillbar = [null!] }, items),
            "inventory" => (skills, items with { Inventory = null! }),
            "item" => (skills, items with { Inventory = [sword with { Item = null! }] }),
            "rarity" => (skills, items with { Inventory = [sword with { Item = sword.Item with { Rarity = (Rarity)99 } }] }),
            "equipment slot" => (skills, items with { Equipment = [items.Equipment[0] with { Slot = null! }] }),
            "chest" => (skills, items with { PendingChests = [null!] }),
            _ => (skills, items with { PendingChests = [new ChestState([null!])] }),
        };
        var session = NewSession();

        Assert.False(CharacterRecord.TryLoad(new CharacterReads(Character(), skills, items), Rules, session, 1, null, out _, out var problem));
        Assert.Contains("missing", problem);
        Assert.Empty(session.Players);
    }

    [Fact]
    public void Kept_worn_items_that_could_pass_the_backends_equipment_limit_get_a_line()
    {
        var slots = Enumerable.Range(1, 31).Select(i => $"slot{i}").Prepend("weapon").ToArray();
        ulong seed = 50;
        var session = new ItemSession(new ItemCatalog([Sword, Ore, Rune], new ItemTuning { EquipmentSlots = slots }), () => ++seed);
        session.StartIds(Start);
        var items = FullItems() with { Equipment = [new EquipmentSlotState("old_slot", Item(20, Sword.Id, Rarity.Mythic))] };
        var log = new List<string>();

        Load(new CharacterReads(Character(), FullSkills(), items), session, log: log);

        Assert.Contains(log, l => l.Contains("1 worn items kept outside the data's 32 slots"));
        log.Clear();
        Load(new CharacterReads(Character(), FullSkills(), FullItems() with { Equipment = items.Equipment }), NewSession(), log: log);
        Assert.DoesNotContain(log, l => l.Contains("worn items kept outside"));
    }

    [Fact]
    public void Kept_skills_that_could_pass_the_backends_skill_limit_get_a_line()
    {
        var skills = Enumerable.Range(1, CharacterRecord.MaxStoredSkills).Select(i => Skill($"warrior.s{i:00}")).ToList();
        var tree = new SkillTreeData { Entries = [.. skills.Select(s => new SkillTreeEntry { SkillId = s.Id })] };
        var rules = new CharacterRules(new LevelTuning(), new Dictionary<CharacterClass, ClassRules> { [CharacterClass.Warrior] = new(tree, skills) });
        var stored = new SkillStateResponse(null, [new LearnedSkillState("warrior.gone", 1, [])], [], 7);
        var log = new List<string>();

        Assert.True(CharacterRecord.TryLoad(new CharacterReads(Character(), stored, FullItems()), rules, NewSession(), 1, log.Add, out _, out var problem), problem);
        Assert.Contains(log, l => l.Contains($"1 stored skills kept beside the tree's {CharacterRecord.MaxStoredSkills}"));

        log.Clear();
        Load(new CharacterReads(Character(), stored, FullItems()), NewSession(), log: log);
        Assert.DoesNotContain(log, l => l.Contains("stored skills kept beside"));
    }
}
