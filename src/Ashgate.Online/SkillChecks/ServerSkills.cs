using Ashgate.Combat.Damage;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;
using Ashgate.Online.Guards;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;

namespace Ashgate.Online.SkillChecks;

/// <summary>
/// One player's skills on the dungeon server (engine-free): the check of a reported skill start against the server's own
/// record (learned rank and branch, cooldown, Wrath for an ultimate, MP for this use, and the forced-state window), the use snapshot built
/// from that record with the equipped items, the rune board and the learned passives as solo builds it (<see cref="Sync"/>), MP,
/// cooldowns and Wrath (the gauge, the perfect-guard roll from the player's own seeded stream, the ultimate and its buff), the skill
/// guard windows counted from each use's start with the shared fresh-press budget, and the party-size Wrath multiplier.
/// The owner's motor still decides where a skill may start (ground, air, once per airtime): the server checks resources and record.
/// Cooldowns and MP count server ticks: the owner's hit-stop, which holds solo's clock, isn't counted, so the server is never stricter
/// than the client. A start's cooldown is judged at its gap tick (<see cref="JudgedStart.GapTick"/>: as sent, with a stall's credit),
/// its MP and Wrath at its arrival; its use runs from its own tick after the clamp.
/// </summary>
public sealed class ServerSkills
{
    /// <summary>The Wrath roll stream's salt, part of the algorithm: changing it changes every player's rolls.</summary>
    public const ulong WrathRollSalt = 0x5752_4154_4852_0001;

    /// <summary>Uses kept for questions about past own ticks (guard windows, rollbacks): at most this many ticks after they ended.</summary>
    public const int KeptUseTicks = 600;

    /// <summary>The most server ticks of MP regen one <see cref="Step"/> catches up after a gap.</summary>
    public const int MaxCatchUpTicks = 600;

    private readonly Dictionary<string, (long ReadyAt, int Length)> _cooldowns = new(StringComparer.Ordinal);
    private readonly List<SkillUse> _uses = [];
    private readonly RuneSkills _runes;
    private readonly ItemTuning _itemTuning;
    private readonly ServerSkillTuning _tuning;
    private readonly LootRng _rolls;
    private WrathEvents _pendingEvents;
    private bool _ownAction;
    private bool _started;
    private long? _lastStep;
    private bool _itemMaxSet;
    private int _equipmentRevision = -1;
    private int _boardRevision = -1;
    private int _treeRevision = -1;

    /// <param name="runes">The class's rune versions of its skills (built once per dungeon from the item and skill data).</param>
    /// <param name="runSeed">The run's seed: the player's Wrath rolls come from their own stream of it.</param>
    public ServerSkills(ServerPlayer player, RuneSkills runes, MpTuning mp, WrathTuning wrath, GuardTuning guard, ServerSkillTuning tuning, ulong runSeed)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(runes);
        ArgumentNullException.ThrowIfNull(mp);
        ArgumentNullException.ThrowIfNull(wrath);
        ArgumentNullException.ThrowIfNull(guard);
        ArgumentNullException.ThrowIfNull(tuning);
        Player = player;
        _runes = runes;
        _itemTuning = player.Items.Inventory.Catalog.Tuning;
        _tuning = tuning.Sanitized(out _);
        Guard = guard.Sanitized(out _);
        Mp = new MpPool(mp);
        _rolls = new LootRng(RollSeed(runSeed, player.PlayerId));
        Wrath = new PlayerWrath(wrath, (min, max) => _rolls.Next(min, max));
        FreshPress = new FreshPressBudget(Guard);
        Sync();
    }

    /// <summary>The seed of a player's Wrath roll stream for a run: apart from every loot stream and from every other player's.</summary>
    public static ulong RollSeed(ulong runSeed, long playerId) => LootRng.Derive(runSeed ^ WrathRollSalt, playerId);

    public ServerPlayer Player { get; }

    public long PlayerId => Player.PlayerId;

    public GuardTuning Guard { get; }

    public MpPool Mp { get; }

    public PlayerWrath Wrath { get; }

    /// <summary>The fresh-press budget shared by the Guard (Q) and the perfect-guard skills: feed it the owner's input frames.</summary>
    public FreshPressBudget FreshPress { get; }

    /// <summary>The equipped items' and the rune board's capped totals as of the last <see cref="Sync"/>.</summary>
    public ItemTotals Items { get; private set; } = ItemTotals.None;

    /// <summary>The learned passives as of the last <see cref="Sync"/>.</summary>
    public PassiveEffects Passives { get; private set; } = PassiveEffects.None;

    /// <summary>The use running now (the last taken, until its length runs out or something ends it), or null.</summary>
    public SkillUse? Running { get; private set; }

    /// <summary>The uses taken in the last <see cref="KeptUseTicks"/>, oldest first.</summary>
    public IReadOnlyList<SkillUse> Uses => _uses;

    /// <summary>
    /// Brings the record's outside effects into the skill tree, as solo's player does every tick (<c>PlayerController.SyncPassives</c>,
    /// <c>ApplyItems</c>, <c>SyncWrath</c>): the learned passives' max MP, the equipped items' and the rune board's capped totals into
    /// the use snapshot and the MP pool's item max (the first time also a full refill), the counted runes' skill versions, the Wrath
    /// gauge unlocked with the branch, and a running buff's damage. Does nothing when none of them changed. Called before every check.
    /// </summary>
    public void Sync()
    {
        var tree = Player.Tree;
        var equipment = Player.Items.Equipment;
        var board = Player.Items.RuneBoard;
        Wrath.SyncBranch(tree.Branch is not null);
        tree.SetBuffDamagePercent(Wrath.DamagePercent);
        if (equipment.Revision == _equipmentRevision && board.Revision == _boardRevision && tree.Revision == _treeRevision && _itemMaxSet) return;
        Passives = tree.Passives;
        Mp.SetPassiveMax(Passives.MaxMp);
        // Gear and the board go through one Capped call, so their percents share the caps, as in solo.
        var runes = board.Effects(tree.IsLearned);
        Items = _itemTuning.Capped(equipment.Effects, runes, Mp.Tuning.MaxMp);
        tree.SetEffects(Items.SkillEffects);
        tree.SetRunes(_runes.For(runes));
        Mp.SetItemMax(Items.Stats.MaxMp);
        if (!_itemMaxSet)
        {
            _itemMaxSet = true;
            Mp.Refill();
        }
        _equipmentRevision = equipment.Revision;
        _boardRevision = board.Revision;
        _treeRevision = tree.Revision;
    }

    /// <summary>
    /// Why <paramref name="skillId"/> can't start at gap tick <paramref name="gapTick"/> (<see cref="JudgedStart.GapTick"/>), or null
    /// when it can, with the use snapshot it would start with. <paramref name="gate"/> is the forced-state check of the start's own tick
    /// (<see cref="DungeonMotion.JudgeRequest"/>); anything but accept refuses. Then, in this order: not learned (a passive, an id the
    /// class lacks, a skill of the branch not chosen), the cooldown at that tick, an ultimate without a full gauge, MP short of this
    /// use's cost.
    /// </summary>
    public SkillRefusalReason? Check(string skillId, long gapTick, RequestGate gate, out ResolvedSkill? skill) =>
        Judge(skillId, gapTick, gate, Mp.Current, null, out skill);

    /// <summary>
    /// Whether a start the owner reported may raise its movement caps (<see cref="DungeonMotion"/>'s skill check): a skill start passes
    /// <see cref="Check"/> at its gap tick after the MP and cooldowns of the skill starts its report already took
    /// (<paramref name="earlier"/>, oldest first); other starts aren't skills' and pass. Changes nothing: <see cref="Start"/> takes
    /// each start once its report is taken, in the same order, so the two agree.
    /// </summary>
    public bool CanStart(JudgedStart start, IReadOnlyList<JudgedStart>? earlier = null)
    {
        if (start.Start.Kind != StartKind.Skill) return true;
        var mp = Mp.Current;
        Dictionary<string, long>? pending = null;
        foreach (var e in earlier ?? [])
        {
            if (e.Start.Kind != StartKind.Skill || Judge(e.Start.ActionId, e.GapTick, RequestGate.Accept, mp, pending, out var taken) is not null) continue;
            mp -= taken!.MpCost;
            if (taken.CooldownTicks > 0) (pending ??= new(StringComparer.Ordinal))[taken.Id] = e.GapTick + taken.CooldownTicks;
        }
        return Judge(start.Start.ActionId, start.GapTick, RequestGate.Accept, mp, pending, out _) is null;
    }

    private SkillRefusalReason? Judge(string skillId, long gapTick, RequestGate gate, int mp, Dictionary<string, long>? pending, out ResolvedSkill? skill)
    {
        skill = null;
        if (gate != RequestGate.Accept) return SkillRefusalReason.ForcedState;
        Sync();
        if (!Player.Tree.TryResolve(skillId, out var use)) return SkillRefusalReason.NotLearned;
        if (CooldownTicksLeft(skillId, gapTick) > 0 || (pending is not null && pending.TryGetValue(skillId, out var readyAt) && readyAt > gapTick))
            return SkillRefusalReason.Cooldown;
        if (use.Data.Role == SkillRole.Ultimate && !Wrath.Gauge.IsFull) return SkillRefusalReason.WrathNotFull;
        if (use.MpCost < 0 || use.MpCost > mp) return SkillRefusalReason.ShortMp;
        skill = use;
        return null;
    }

    /// <summary>A start whose gap tick is its own tick (no stall, no clamp): as <see cref="Start(JudgedStart, RequestGate, out SkillRefusalReason?)"/>.</summary>
    public SkillUse? Start(ReportedStart start, RequestGate gate, out SkillRefusalReason? refusal)
    {
        ArgumentNullException.ThrowIfNull(start);
        return Start(new JudgedStart(start, start.OwnTick), gate, out refusal);
    }

    /// <summary>
    /// Takes the skill start of a taken report (<see cref="MotionResult.JudgedStarts"/>) when <see cref="Check"/> allows: ends the running
    /// use at the start's own tick as the player's own action, pays this use's MP, starts its cooldown from the start's gap tick (so a
    /// stall's late arrival doesn't push it back), asks the fresh-press budget for a perfect-guard skill (the start counts as a Q press),
    /// and returns the use. Null with the reason when refused.
    /// </summary>
    public SkillUse? Start(JudgedStart judged, RequestGate gate, out SkillRefusalReason? refusal)
    {
        var start = judged.Start;
        ArgumentNullException.ThrowIfNull(start);
        if (start.Kind != StartKind.Skill) throw new ArgumentException("not a skill start", nameof(judged));
        refusal = Check(start.ActionId, judged.GapTick, gate, out var skill);
        if (refusal is not null) return null;
        var tick = start.OwnTick;
        Interrupt(tick, ownAction: true);
        Mp.TrySpend(skill!.MpCost);
        long? readyAt = null;
        if (skill.CooldownTicks > 0)
        {
            readyAt = judged.GapTick + skill.CooldownTicks;
            _cooldowns[skill.Id] = (readyAt.Value, skill.CooldownTicks);
        }
        var perfect = skill.Data.PerfectGuardTicks > 0 && FreshPress.SkillStart(tick);
        var use = new SkillUse(skill, tick, perfect, skill.MpCost, readyAt);
        _uses.Add(use);
        _uses.RemoveAll(u => !ReferenceEquals(u, use) && u.StartTick + Math.Max(u.Skill.TotalTicks, 1) + KeptUseTicks < tick);
        Running = use;
        _started = true;
        return use;
    }

    /// <summary>
    /// Something ended the running use on own tick <paramref name="tick"/>: the player's own action (a dodge, an attack, a guard press,
    /// a jump; <paramref name="ownAction"/>) or not (a hit's reaction, a forced state, death). Decided on the use's own ticks, whether or
    /// not a <see cref="Step"/> saw it run: an ultimate cut short in its startup by the player's own action empties the gauge, one
    /// something else stopped keeps it, and one that already passed its first active tick unfired fires now. The next
    /// <see cref="Step"/> reports what this did.
    /// </summary>
    public void Interrupt(long tick, bool ownAction)
    {
        if (Running is { } use && use.SkillTickAt(tick) is { } skillTick)
        {
            use.EndedTick = tick;
            if (use.Skill.Data.Role == SkillRole.Ultimate && !use.FiredWrath)
            {
                var events = skillTick < use.Skill.Data.ActiveTicks.Start ? Wrath.EndStartup(ownAction) : Wrath.Fire(use.Skill);
                if ((events & WrathEvents.UltimateFired) != 0) use.FiredWrath = true;
                _pendingEvents |= events;
            }
        }
        Running = null;
        _ownAction |= ownAction;
    }

    /// <summary>
    /// One server tick: MP regenerates (catching up a gap, at most <see cref="MaxCatchUpTicks"/>), the Wrath record steps with the running
    /// use (its first active tick empties the gauge and starts the buff, the buff counts down), and a running buff's damage joins the
    /// next use snapshots. An ultimate that reaches its first active tick without a full gauge ends (<see cref="WrathEvents.UltimateRefused"/>:
    /// the caller closes its activations).
    /// </summary>
    public WrathEvents Step(long serverTick)
    {
        if (_lastStep is { } last && serverTick <= last) return WrathEvents.None;
        var ticks = _lastStep is { } previous ? Math.Min(serverTick - previous, MaxCatchUpTicks) : 1;
        for (var i = 0; i < ticks; i++) Mp.Tick();
        _lastStep = serverTick;
        var use = Running;
        var skillTick = use?.SkillTickAt(serverTick);
        if (skillTick is null) use = Running = null;
        var events = _pendingEvents | Wrath.Step(use?.Skill, skillTick ?? 0, _ownAction, _started);
        _pendingEvents = WrathEvents.None;
        _ownAction = _started = false;
        if (use is not null && (events & WrathEvents.UltimateFired) != 0) use.FiredWrath = true;
        if (use is not null && (events & WrathEvents.UltimateRefused) != 0)
        {
            use.EndedTick = serverTick;
            Running = null;
        }
        Player.Tree.SetBuffDamagePercent(Wrath.DamagePercent);
        return events;
    }

    /// <summary>
    /// Gives back a use that never ran (a hit held for the player's lag landed at or before its start, or stopped an ultimate in its
    /// startup): its MP, its cooldown (when no later use started it again), and, when its ultimate already fired, the full gauge with its
    /// buff ended, so the player ends as solo's would. The use opens no more guard windows. False when it was already given back.
    /// </summary>
    public bool Refund(SkillUse use)
    {
        ArgumentNullException.ThrowIfNull(use);
        if (use.Refunded || !_uses.Contains(use)) return false;
        use.Refunded = true;
        Mp.GiveBack(use.MpPaid);
        if (use.CooldownReadyAt is { } readyAt && _cooldowns.TryGetValue(use.SkillId, out var running) && running.ReadyAt == readyAt)
            _cooldowns.Remove(use.SkillId);
        if (use.FiredWrath) Wrath.UndoUltimate();
        if (ReferenceEquals(Running, use))
        {
            // An ultimate given back in its startup never ran, so a later own action doesn't cancel it.
            if (!use.FiredWrath && use.Skill.Data.Role == SkillRole.Ultimate) Wrath.EndStartup(ownAction: false);
            Running = null;
        }
        Player.Tree.SetBuffDamagePercent(Wrath.DamagePercent);
        return true;
    }

    /// <summary>The use running on own tick <paramref name="tick"/> (<see cref="SkillUse.SkillTickAt"/>), or null.</summary>
    public SkillUse? UseAt(long tick, int frozenTicks = 0)
    {
        for (var i = _uses.Count - 1; i >= 0; i--)
            if (_uses[i].SkillTickAt(tick, frozenTicks) is not null) return _uses[i];
        return null;
    }

    /// <summary>The skill guard on own tick <paramref name="tick"/> (<see cref="SkillUse.GuardAt"/>), or null; the Guard (Q) itself is not checked here.</summary>
    public GuardSnapshot? SkillGuardAt(long tick, int frozenTicks = 0) => UseAt(tick, frozenTicks)?.GuardAt(tick, Guard.ArcDegrees, frozenTicks);

    /// <summary>Ticks until <paramref name="skillId"/> may start again, as of tick <paramref name="tick"/>; 0 when ready.</summary>
    public int CooldownTicksLeft(string skillId, long tick) =>
        skillId is not null && _cooldowns.TryGetValue(skillId, out var c) ? (int)Math.Clamp(c.ReadyAt - tick, 0, int.MaxValue) : 0;

    /// <summary>The party now has <paramref name="connected"/> connected members: the Wrath fill multiplier for that size (assumption 10).</summary>
    public void SetPartySize(int connected) => Wrath.Gauge.SetFillScale(_tuning.WrathFillFor(connected));

    /// <summary>
    /// The run starts, as solo's <c>PlayerController.OnRunStarted</c>: the gauge starts empty and any buff ends, and a living player's MP
    /// is refilled when the MP data says so (with the items' max).
    /// </summary>
    public void OnRunStart(bool living)
    {
        Wrath.OnRunStart();
        Sync();
        if (living && Mp.Tuning.RefillOnRunStart) Mp.Refill();
    }

    /// <summary>A hit of the player's removed <paramref name="hpRemoved"/> HP (<see cref="PlayerWrath.OnHitDealt"/>).</summary>
    public bool OnHitDealt(int hpRemoved, bool fills) => Wrath.OnHitDealt(hpRemoved, fills);

    /// <summary>
    /// A hit on the player on own tick <paramref name="tick"/>: a perfect guard rolls from the player's own stream in the range the
    /// learned passives and the equipped items give (<see cref="PlayerWrath.OnHitTaken(HitOutcome, int, bool, bool, PassiveEffects, ItemStats, ItemTuning)"/>);
    /// nothing fills while the player's own ultimate runs at that tick.
    /// </summary>
    public bool OnHitTaken(HitOutcome outcome, int hpLost, bool killed, long tick)
    {
        Sync();
        var duringOwnUltimate = UseAt(tick)?.Skill.Data.Role == SkillRole.Ultimate;
        return Wrath.OnHitTaken(outcome, hpLost, killed, duringOwnUltimate, Passives, Items.Stats, _itemTuning);
    }

    /// <summary>The server's MP, cooldowns and Wrath as of server tick <paramref name="serverTick"/>, for the owner's client.</summary>
    public SkillResourcesMessage Resources(long serverTick)
    {
        var cooldowns = _cooldowns
            .Where(c => c.Value.ReadyAt > serverTick)
            .OrderBy(c => c.Key, StringComparer.Ordinal)
            .Take(SkillResourcesMessage.MaxCooldowns)
            .Select(c => new CooldownEntry(c.Key, (int)Math.Min(c.Value.ReadyAt - serverTick, c.Value.Length), c.Value.Length));
        var gauge = Wrath.Gauge;
        var buffTicks = Math.Clamp(Wrath.BuffTicksLeft, 0, UltimateBuff.MaxDurationTicks);
        var buff = buffTicks > 0 ? Wrath.BuffSkillId ?? "" : "";
        return new SkillResourcesMessage(Math.Max(serverTick, 0), Mp.Current, Mp.Max, gauge.IsUnlocked, gauge.IsUnlocked ? gauge.Current : 0, gauge.Max,
            buff, buff.Length > 0 ? buffTicks : 0, new ValueList<CooldownEntry>(cooldowns));
    }
}
