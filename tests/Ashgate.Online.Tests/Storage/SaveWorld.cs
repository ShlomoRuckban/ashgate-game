using Ashgate.BackendClient;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Items;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;
using Ashgate.Online.Characters;
using Ashgate.Online.Storage;
using GameRarity = Ashgate.Combat.Items.Rarity;
using Rarity = Ashgate.BackendClient.Rarity;

namespace Ashgate.Online.Tests.Storage;

/// <summary>A server's saves over a store, with one item session and a small skill tree (a basic skill, a level 3 skill, a branch A skill).</summary>
public sealed class SaveWorld
{
    public const long StartId = 1000;

    public SaveWorld(ICharacterStore? store = null, SaveTuning? tuning = null)
    {
        Memory = store as MemoryCharacterStore ?? new MemoryCharacterStore();
        Store = store ?? Memory;
        ulong seed = 50;
        Session = new ItemSession(new ItemCatalog([Sword, Ore]), () => ++seed);
        Session.StartIds(StartId);
        Saves = new CharacterSaves(Store, tuning, Lines.Add);
        Saves.Alerted += Alerts.Add;
        Saves.Released += Releases.Add;
    }

    public MemoryCharacterStore Memory { get; }

    public ICharacterStore Store { get; }

    public ItemSession Session { get; }

    public CharacterSaves Saves { get; }

    public List<string> Lines { get; } = [];

    public List<SaveAlert> Alerts { get; } = [];

    public List<CharacterRelease> Releases { get; } = [];

    public long Tick { get; private set; } = 1000;

    public static ItemData Sword => new()
    {
        Id = "gear.test_sword", Name = "Test Sword", Kind = ItemKind.Gear, Slot = "weapon", Stats = [new ItemStats { SkillDamagePercent = 2 }],
    };

    public static ItemData Ore => new() { Id = "material.test_ore", Name = "Test Ore", Kind = ItemKind.Material, Rarity = GameRarity.Uncommon };

    public static CharacterRules Rules { get; } = new(new LevelTuning(), new Dictionary<CharacterClass, ClassRules>
    {
        [CharacterClass.Warrior] = new(new SkillTreeData
        {
            Entries =
            [
                new() { SkillId = "warrior.rise" },
                new() { SkillId = "warrior.cut", RequiredLevel = 3 },
                new() { SkillId = "warrior.wall", RequiredLevel = 10 },
            ],
        }, [Skill("warrior.rise", SkillRole.BasicSet, sequence: "S+L"), Skill("warrior.cut"), Skill("warrior.wall", section: SkillSection.BranchA)]),
    });

    public static SkillData Skill(string id, SkillRole role = SkillRole.Normal, SkillSection section = SkillSection.Base, string? sequence = null)
    {
        var skill = new SkillData
        {
            Id = id, Role = role, Section = section, MpCost = 15, CooldownTicks = 240,
            Sequence = sequence is null ? null : InputSequence.Parse(sequence),
            Frames = new AttackData
            {
                StartupTicks = 6, ActiveTicks = 4, RecoveryTicks = 20, ChainWindow = TickWindow.None, CancelWindow = new(10, 29),
                CancelledBy = AttackCancels.Dodge, LungeDistance = 0f, Damage = 0,
            },
            Hits = [new SkillHit { Window = new(6, 9), Damage = 10, Kind = AttackKind.Basic, HitStopTicks = 4, KnockbackDistance = 0.3f, KnockbackTicks = 6 }],
        }.Sanitized(out var problems);
        Assert.Empty(problems);
        return skill;
    }

    public static readonly RngState Generator = new(0x8000_0000_0000_0001, 7, 3, 0);

    /// <summary>
    /// Stores a character exactly as its record writes it back (the basic skill at rank 1, a sword, a generator), so a load
    /// changes nothing; with <paramref name="generator"/> false it has none, which the load seeds.
    /// </summary>
    public Guid Seed(int level = 5, long xp = 0, AdvancedBranch? branch = null, uint version = 7, bool generator = true, long itemId = 10)
    {
        var id = Guid.NewGuid();
        Memory.Add(
            new CharacterResponse(id, "Tester", CharacterClass.Warrior, branch?.ToString(), level, xp, 55, DateTimeOffset.UnixEpoch, version),
            new SkillStateResponse(branch, [new LearnedSkillState("warrior.rise", 1, [])], [], version),
            new ItemStateResponse([new InventorySlotState(0, new ItemState(itemId, Sword.Id, Rarity.Rare, 0, 1))], [], [], [],
                generator ? Generator : null, version));
        return id;
    }

    /// <summary>The character's three reads at one version.</summary>
    public CharacterReads ReadAll(Guid id)
    {
        var read = Store.ReadAllAsync(id).GetAwaiter().GetResult();
        Assert.True(read.IsOk, $"setup: read failed: {read.Message}");
        return read.Reads!;
    }

    public CharacterRecord Load(Guid id, long playerId = 1)
    {
        Assert.True(Saves.TryLoad(ReadAll(id), Rules, Session, playerId, out var record, out var problem), $"setup: load refused: {problem}");
        return record;
    }

    /// <summary>One update per tick for <paramref name="ticks"/> ticks.</summary>
    public void Run(int ticks = 1)
    {
        for (var i = 0; i < ticks; i++) Saves.Update(++Tick);
    }

    /// <summary>Updates at the same tick until <paramref name="done"/> (for store calls finishing on another thread).</summary>
    public void UpdateUntil(Func<bool> done, int timeoutMs = TestWaits.DeadlineMs)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            Saves.Update(Tick);
            if (done()) return;
            Assert.True(watch.ElapsedMilliseconds < timeoutMs, "timed out waiting for the saves");
            Thread.Sleep(1);
        }
    }

    /// <summary>Gives <paramref name="record"/> a new ore stack, changing its items.</summary>
    public void GiveOre(CharacterRecord record, int count = 3)
    {
        var added = record.Items.Inventory.TryAdd(Session.Ids.Issue(Ore, GameRarity.Uncommon, count));
        Assert.Equal(ItemRefusal.None, added.Refusal);
    }

    public IEnumerable<StoreLogEntry> Writes(Guid id) =>
        Memory.Log.Where(e => e.Id == id && e.Call is StoreCall.SetProgress or StoreCall.SetSkills or StoreCall.SetItems);
}
