using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Targets;
using Ashgate.Controls;
using Ashgate.Dev;
using Ashgate.Enemies;
using Ashgate.Hits;
using Ashgate.Combat.Items;
using Ashgate.Items;
using Ashgate.Run;
using Ashgate.Skills;
using Ashgate.World;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// The player's body. Each gameplay tick (<see cref="PlayerInput.Clock"/>) it reads
/// the <see cref="PlayerInput"/> frame (never raw keys), runs the engine-free
/// <see cref="CharacterMotor"/>, moves with <c>MoveAndSlide</c> and turns to the
/// motor's facing. While the clock is paused the body stays where it is.
/// Basic attacks come from the same motor step: during an attack's active
/// ticks its <see cref="Hitbox"/> is live, stepped on the gameplay tick, and
/// hits go through the <see cref="HitPipeline"/>. A landed hit's hit-stop,
/// dealt or taken, holds the gameplay clock (motor, hitboxes and swing pose freeze).
/// Tunables are the exported properties below.
/// </summary>
public partial class PlayerController : CharacterBody3D, IDevCheatTarget, IHittable, IDamageDealer
{
    /// <summary>Group the player is in, so tools (camera, dev console) can find it from any scene.</summary>
    public const string Group = IDevCheatTarget.PlayerGroup;

    [Export] public NodePath PlayerInputPath { get; set; } = "../PlayerInput";

    /// <summary>Visual root, squashed during the landing state.</summary>
    [Export] public NodePath VisualPath { get; set; } = "Character";

    [ExportGroup("Run")]
    [Export(PropertyHint.Range, "0.5,20,0.1,suffix:m/s")] public float RunSpeed { get; set; } = 6f;

    /// <summary>Move speed while holstered; keep it above chained dodges (about 10 m/s with <c>config/dodge.tres</c>).</summary>
    [Export(PropertyHint.Range, "0.5,30,0.1,suffix:m/s")] public float SprintSpeed { get; set; } = 12f;
    [Export(PropertyHint.Range, "1,200,1,suffix:m/s²")] public float GroundAcceleration { get; set; } = 45f;
    [Export(PropertyHint.Range, "1,200,1,suffix:m/s²")] public float GroundDeceleration { get; set; } = 60f;
    [Export(PropertyHint.Range, "30,3600,10,suffix:°/s")] public float TurnSpeedDegrees { get; set; } = 900f;

    [ExportGroup("Jump and air")]
    [Export(PropertyHint.Range, "0.1,5,0.05,suffix:m")] public float JumpHeight { get; set; } = 1.3f;
    [Export(PropertyHint.Range, "1,100,0.5,suffix:m/s²")] public float Gravity { get; set; } = 28f;
    [Export(PropertyHint.Range, "1,5,0.05")] public float FallGravityMultiplier { get; set; } = 1.5f;
    [Export(PropertyHint.Range, "1,5,0.05")] public float JumpReleaseGravityMultiplier { get; set; } = 2f;
    [Export(PropertyHint.Range, "1,100,1,suffix:m/s")] public float MaxFallSpeed { get; set; } = 30f;
    [Export(PropertyHint.Range, "0,200,1,suffix:m/s²")] public float AirAcceleration { get; set; } = 20f;
    [Export(PropertyHint.Range, "0,200,1,suffix:m/s²")] public float AirDeceleration { get; set; } = 4f;
    [Export(PropertyHint.Range, "0,30,1,suffix:ticks")] public int CoyoteTicks { get; set; } = 6;
    [Export(PropertyHint.Range, "0,30,1,suffix:ticks")] public int JumpBufferTicks { get; set; } = 6;

    [ExportGroup("Landing")]
    [Export(PropertyHint.Range, "0,60,1,suffix:ticks")] public int LandingTicks { get; set; } = 6;
    [Export(PropertyHint.Range, "0,30,0.5,suffix:m/s")] public float LandingMinFallSpeed { get; set; } = 11f;
    [Export(PropertyHint.Range, "0,1,0.05")] public float LandingSpeedFactor { get; set; } = 0.5f;

    /// <summary>How much the visual squashes at the start of the landing state (0 = none).</summary>
    [Export(PropertyHint.Range, "0,0.5,0.01")] public float LandingSquash { get; set; } = 0.12f;

    /// <summary>Dodge frame data (<c>config/dodge.tres</c>). Missing = built-in defaults, with a warning.</summary>
    [ExportGroup("Dodge")]
    [Export] public DodgeData? DodgeFrames { get; set; }

    /// <summary>Basic chain frame data (<c>config/warrior_attacks.tres</c>). Missing = built-in defaults, with a warning.</summary>
    [ExportGroup("Attacks")]
    [Export] public AttackChainData? Attacks { get; set; }

    /// <summary>Prefix of the attack ids the resolver knows this character's attacks by (<c>warrior.L1</c>).</summary>
    [Export] public string AttackIdPrefix { get; set; } = "warrior";

    /// <summary>
    /// False where there is no combat (the town, working assumption 2): clicks, skill keys, Q and F never start an attack, a
    /// skill, the guard or the down attack, and are dropped as made; moving, jumping, dodging and holstering still work.
    /// </summary>
    [ExportGroup("Combat")]
    [Export] public bool CombatAllowed { get; set; } = true;

    /// <summary>The skill <c>S+LMB</c> on the ground starts as the launcher (<c>config/skills/warrior_launcher.tres</c>).</summary>
    [ExportGroup("Skills")]
    [Export] public string LaunchSkillId { get; set; } = "warrior.launcher";

    /// <summary>
    /// Which player's session progress (skills, skillbar, MP, cooldowns; <see cref="SkillSession"/>) this body uses. It
    /// stays the same across scenes, unlike the node; the one local player is 1 until online play. Set it before the node
    /// enters the tree: a change while it is in the tree is refused (a warning), since its entity id is held from entering
    /// until it leaves.
    /// </summary>
    [Export]
    public long PlayerId
    {
        get => _playerId;
        set
        {
            if (value != _playerId && IsInsideTree())
            {
                GD.PushWarning($"[player] {Name}: PlayerId can't change from {_playerId} to {value} while in the tree; it stays {_playerId} " +
                               "(set PlayerId before adding the node)");
                return;
            }
            _playerId = value;
        }
    }

    private long _playerId = 1;

    /// <summary>
    /// The id hit claims, hit events and the run name this player by (<see cref="Entities"/>): its <see cref="PlayerId"/> while
    /// it is the node in the tree holding it, else an issued id; 0 before it first enters the tree. <see cref="Life"/> always
    /// carries the same id.
    /// </summary>
    public ulong EntityId { get; private set; }

    /// <summary>Called by <see cref="Entities"/> when this node takes over its <see cref="PlayerId"/> from a node that left.</summary>
    internal void TakeEntityId(ulong id) => UseEntityId(id);

    private void UseEntityId(ulong id)
    {
        EntityId = id;
        Life.UseId(id);
        MatchRun();
    }

    /// <summary>
    /// A body taking a run player's id is dead or out when the run counts that player so. Before the motor is built this
    /// waits: <see cref="BuildMotor"/> makes a new life and does it then. A body already dead only goes out.
    /// </summary>
    private void MatchRun()
    {
        if (!_motorBuilt) return;
        var wasDead = Life.State == LifeState.Dead;
        var life = Life.MatchRun(RunState.Current);
        if ((life & LifeEvents.Died) == 0) return;
        if (!wasDead) OnDied((life & LifeEvents.Out) != 0);
        else if ((life & LifeEvents.Out) != 0)
        {
            UpdateVisual();
            WentOut?.Invoke();
        }
    }

    // Stays false for a body without input (BuildMotor never runs), so such a body is never lined up with the run.
    private bool _motorBuilt;

    /// <summary>How far past this tick's attack motion the ledge probe looks for floor.</summary>
    [Export(PropertyHint.Range, "0,1,0.01,suffix:m")] public float LedgeProbeMargin { get; set; } = 0.1f;

    /// <summary>How far above and below the feet the ledge probe looks for floor.</summary>
    [Export(PropertyHint.Range, "0.05,2,0.05,suffix:m")] public float LedgeProbeDepth { get; set; } = 0.3f;

    /// <summary>Layers that count as floor for the ledge probe (<c>world</c>).</summary>
    [Export(PropertyHint.Layers3DPhysics)] public uint LedgeProbeMask { get; set; } = 1;

    /// <summary>How far below the feet the air slam's height probe looks for floor (on <see cref="LedgeProbeMask"/>); beyond it counts as high enough.</summary>
    [Export(PropertyHint.Range, "1,200,1,suffix:m")] public float FloorProbeRange { get; set; } = 50f;

    [Export] public NodePath WeaponSocketPath { get; set; } = "Character/WeaponSocket";
    [Export] public NodePath ShieldSocketPath { get; set; } = "Character/ShieldSocket";

    /// <summary>Guard data (<c>config/guard.tres</c>). Missing = built-in defaults, with a warning.</summary>
    [ExportGroup("Guard")]
    [Export] public GuardData? GuardFrames { get; set; }

    /// <summary>Flinch, knockdown and get-up data (<c>config/player_reactions.tres</c>). Missing = built-in defaults, with a warning.</summary>
    [ExportGroup("Hit reactions")]
    [Export] public ReactionData? Reactions { get; set; }

    /// <summary>The cap on freezes from hits the player takes (<c>config/freeze_budget.tres</c>). Missing = built-in defaults, with a warning.</summary>
    [Export] public FreezeBudgetData? ReceivedFreezeBudget { get; set; }

    /// <summary>How far the visual tips back during a flinch (placeholder pose).</summary>
    [Export(PropertyHint.Range, "0,45,0.5,suffix:°")] public float FlinchLeanDegrees { get; set; } = 12f;

    /// <summary>How far the visual tips over while floored (placeholder pose).</summary>
    [Export(PropertyHint.Range, "0,90,0.5,suffix:°")] public float KnockdownTiltDegrees { get; set; } = 80f;

    /// <summary>HP and revive data (<c>config/player_life.tres</c>). Missing = built-in defaults, with a warning.</summary>
    [ExportGroup("Life")]
    [Export] public PlayerLifeData? LifeData { get; set; }

    /// <summary>How far the visual tips over while dead (placeholder pose).</summary>
    [Export(PropertyHint.Range, "0,90,0.5,suffix:°")] public float DeadTiltDegrees { get; set; } = 90f;

    /// <summary>Frames the body stays solid, then see-through, while the revive invulnerability runs (placeholder cue).</summary>
    [Export(PropertyHint.Range, "1,30,1,suffix:frames")] public int ReviveBlinkFrames { get; set; } = 4;

    /// <summary>How see-through the body is on the cue's faded frames (0 solid, 1 invisible).</summary>
    [Export(PropertyHint.Range, "0,1,0.05")] public float ReviveBlinkTransparency { get; set; } = 0.7f;

    /// <summary>The revive invulnerability cue is running (set each physics frame).</summary>
    public bool ReviveCueRunning { get; private set; }

    /// <summary>The body is see-through this frame (one of the cue's faded frames).</summary>
    public bool BodyFaded { get; private set; }

    /// <summary>Least horizontal speed off an enemy the player landed on: enemies are never floor.</summary>
    [ExportGroup("Enemies")]
    [Export(PropertyHint.Range, "0.5,20,0.1,suffix:m/s")] public float SlideOffEnemySpeed { get; set; } = 3f;

    /// <summary>How head on a body contact must be to stop the movement skill: the least cosine between the contact's push and the facing.</summary>
    [Export(PropertyHint.Range, "0,1,0.05")] public float MovementSkillStopContactCos { get; set; } = 0.7f;

    /// <summary>
    /// A body the movement skill pushed counts as pinned (a wall on the push side) once it has covered less than this share of
    /// the push's distance so far, from <see cref="MovementSkillPinnedAfterTicks"/> ticks into the push, and static world geometry
    /// blocks it along the push: it stops being passed through. A body blocked only by another body stays passed through.
    /// </summary>
    [Export(PropertyHint.Range, "0,1,0.05")] public float MovementSkillPinnedShare { get; set; } = 0.5f;

    [Export(PropertyHint.Range, "1,30,1,suffix:ticks")] public int MovementSkillPinnedAfterTicks { get; set; } = 1;

    private PlayerInput? _input;
    private Node3D? _visual;
    private CharacterMotor _motor = new(new MovementTuning());
    private BufferedMotorActions? _actions;
    private BufferedAttackActions? _attackActions;
    private BufferedLaunchActions? _launchActions;
    private BufferedSkillActions? _skillActions;
    private BufferedDownAttackActions? _downAttackActions;
    private readonly Dictionary<ChainStep, Hitbox> _hitboxes = [];
    private readonly Dictionary<string, SkillHitbox> _skillHitboxes = [];
    // Targets the running movement skill hit that its push didn't move; cleared when a skill starts, and per target when a later hit moves it.
    private readonly HashSet<ulong> _unmovedByMovementSkill = [];
    // Bodies the running movement skill pushed aside: it passes through them until it ends, so their sideways push doesn't block it.
    private readonly List<PushedBody> _pushedByMovementSkill = [];
    // Bodies whose pass-through ended while they still overlapped the player: their exceptions stay until the two separate.
    private readonly List<PhysicsBody3D> _separatingFromMovementSkill = [];

    // In the run: the physics tick a run blast last sent a claim for each target, and the tick a blast last moved it (RunBlocked).
    private readonly Dictionary<ulong, long> _runBlastReached = [];
    private readonly Dictionary<ulong, long> _runBlastMoved = [];

    private sealed record PushedBody(PhysicsBody3D Body, Vector3 From, Vector3 Direction, float Distance, int Ticks);

    // The world and the blockers layers: geometry that never moves, so a body pressed against it is pinned.
    private const uint StaticWorldLayers = (1u << 0) | (1u << 2);
    private PlayerSkills? _skillProgress;
    private ResolvedSkill? _setUpSkill;
    private Direction _setUpSide;
    private Hitbox? _downAttackHitbox;
    private readonly List<Hitbox> _airHitboxes = [];
    private Hitbox? _slamHitbox;
    private AttackSwing? _swing;
    private GuardPose? _guardPose;
    private HolsterPose? _holsterPose;
    private Node3D? _shieldSocket;
    private Transform3D _shieldInHand;
    private long _lastStepTick = long.MinValue;
    private long _pendingGuardPressTick = -1;

    /// <summary>The floor flag the motor got this tick: on the floor, and not resting on an enemy.</summary>
    public bool StandsOnFloor { get; private set; }

    /// <summary>The feet's height above the floor below that the motor got this tick (0 on the floor).</summary>
    public float FloorDistance { get; private set; }

    /// <summary>The movement state; read-only for other nodes.</summary>
    public CharacterMotor Motor => _motor;

    /// <summary>Events of the latest physics tick (none while the gameplay clock is paused).</summary>
    public MotorEvents LastEvents { get; private set; }

    /// <summary>Dev cheat: hits are ignored (<see cref="HitRules"/>). Only the dev console sets it.</summary>
    public bool GodMode { get; set; }

    /// <summary>
    /// Set when the dungeon run ends (cleared or failed): hits are ignored like god mode, so a zone or shot still in flight
    /// can't hurt or kill the player behind the results screen. A new scene makes a new player without it.
    /// </summary>
    public bool ImmuneAfterRun { get; set; }

    /// <summary>In the dodge's, the get-up's or the revive's invulnerable window, as of the latest physics tick.</summary>
    public bool IsInvulnerable => _motor.IsInvulnerable || Life.IsInvulnerable;

    public Team Team => Team.Players;

    /// <summary>HP, death and revives. Replaced when the motor is built (the data is read then).</summary>
    public PlayerLife Life { get; private set; } = new(0, new PlayerLifeTuning());

    /// <summary>Not dead and not out: enemies target only living players, and only a living player seals a room.</summary>
    public bool IsLiving => Life.IsLiving;

    /// <summary>Whether <paramref name="node"/> (a node in the player group) counts as a living player; nodes that aren't a <see cref="PlayerController"/> always do.</summary>
    public static bool IsLivingPlayer(Node node) => node is not PlayerController player || player.IsLiving;

    /// <summary>The "damage taken" event: a landed hit took HP, with the HP lost (overkill not counted).</summary>
    public event Action<int>? TookDamage;

    /// <summary>Raised on the tick HP reaches 0 (before <see cref="WentOut"/> when it was the last revive).</summary>
    public event Action? Died;

    /// <summary>
    /// Raised when a death used the run's last revive, or when a body already dead takes over a player the run counts out:
    /// the player stays out.
    /// </summary>
    public event Action? WentOut;

    public event Action? Revived;

    /// <summary>Deaths since the scene started.</summary>
    public int Deaths { get; private set; }

    public int Revives { get; private set; }

    /// <summary>
    /// World (physics) tick of the latest fresh guard press, or -1. The world tick,
    /// not the gameplay tick, because claims are stamped with it (see <see cref="GuardSnapshot"/>).
    /// </summary>
    public long FreshGuardPressTick { get; private set; } = -1;

    /// <summary>World (physics) tick the latest skill started on, or -1; a skill's perfect-guard window counts from it.</summary>
    public long SkillStartTick { get; private set; } = -1;

    /// <summary>
    /// The state the resolver decides hits by, with the raised guard or a skill's guard window (null when neither is up), the
    /// posture (attacks pass over a floored, getting-up or dead player), the HP left (a hit takes at most that), the running
    /// skill's super armor, the learned passives' damage resistance with the fraction it carries, and a running ultimate buff's.
    /// </summary>
    public TargetSnapshot HitState => new(IsInvulnerable, GodMode || ImmuneAfterRun, Team, _motor.Posture,
        Guard: _motor.GuardFor(FreshGuardPressTick, SkillStartTick), HpLeft: Life.Hp, SuperArmor: _motor.SuperArmorResistance,
        DamageResistance: Passives.DamageResistancePercent, DamageCarry: Life.DamageCarry, BuffResistance: _skillProgress?.Wrath.DamageResistancePercent ?? 0);

    /// <summary>
    /// The learned passives' damage percent plus a running ultimate buff's, which the hit pipeline adds to every basic attack
    /// this player opens (skills take the same sum in their use snapshot).
    /// </summary>
    public int DamagePercent => Math.Min(SkillData.MaxDamagePercent, Passives.DamagePercent + (_skillProgress?.Wrath.DamagePercent ?? 0));

    /// <summary>This player's Wrath gauge and ultimate buff (session progress), or null before the motor is built.</summary>
    public PlayerWrath? Wrath => _skillProgress?.Wrath;

    /// <summary>
    /// Keeps the Wrath record in step with the tree: the gauge unlocks, empty, once a branch is chosen (and locks without one),
    /// and a running buff's damage joins the skills' use snapshots. Called every tick and right after a tree change.
    /// </summary>
    public void SyncWrath()
    {
        if (_skillProgress is not { } progress) return;
        progress.Wrath.SyncBranch(progress.Tree.Branch is not null);
        progress.Tree.SetBuffDamagePercent(progress.Wrath.DamagePercent);
    }

    /// <summary>World (physics) tick of the latest ultimate's first active tick (the gauge emptied), or -1.</summary>
    public long LastUltimateTick { get; private set; } = -1;

    /// <summary>Ultimates that reached their first active tick with a full gauge since this body was built.</summary>
    public int UltimatesFired { get; private set; }

    // The player's own presses that end a running skill: an ultimate cut short by one in its startup spends the gauge.
    private const MotorEvents OwnActions = MotorEvents.AttackStarted | MotorEvents.DodgeStarted | MotorEvents.GuardStarted | MotorEvents.Jumped;

    /// <summary>One gameplay tick of the Wrath record, after the motor's step: the ultimate's first active tick and the buff's count.</summary>
    private void StepWrath()
    {
        if (_skillProgress is not { } progress) return;
        var events = progress.Wrath.Step(_motor.Chain.Skill, _motor.Chain.Tick, (LastEvents & OwnActions) != 0,
            started: (LastEvents & MotorEvents.SkillStarted) != 0);
        if ((events & WrathEvents.UltimateRefused) != 0)
        {
            // Before the hitboxes step: the refused ultimate opens none.
            LastEvents |= _motor.EndSkill();
            CancelHitboxes();
        }
        if ((events & WrathEvents.UltimateFired) != 0)
        {
            UltimatesFired++;
            LastUltimateTick = WorldClock.Tick;
            ShowUltimateFlash(_motor.Chain.Skill);
        }
        SyncWrath();
    }

    private SkillTree? _passiveTree;
    private int _passiveRevision = -1;

    /// <summary>
    /// The sum of this player's learned passive skills (<see cref="SkillTree.Passives"/>) as of the last <see cref="SyncPassives"/>.
    /// Reading it changes nothing, so the HP a hit is resolved against and the HP it is taken from always agree.
    /// </summary>
    public PassiveEffects Passives { get; private set; } = PassiveEffects.None;

    /// <summary>
    /// Takes up passives learned, ranked, forgotten or reset since the last call: <see cref="Passives"/> and the max HP and MP
    /// bonuses on <see cref="Life"/> and the MP pool. Called at the start of every tick and right after every tree change.
    /// </summary>
    public void SyncPassives()
    {
        if (_skillProgress?.Tree is not { } tree)
        {
            Passives = PassiveEffects.None;
            return;
        }
        if (ReferenceEquals(tree, _passiveTree) && tree.Revision == _passiveRevision) return;
        _passiveTree = tree;
        _passiveRevision = tree.Revision;
        Passives = tree.Passives;
        Life.SetPassiveMaxHp(Passives.MaxHp);
        _skillProgress.User.Mp.SetPassiveMax(Passives.MaxMp);
    }

    private Equipment? _itemEquipment;
    private int _itemEquipmentRevision = -1;
    private RuneBoard? _itemBoard;
    private int _itemBoardRevision = -1;
    private SkillTree? _itemTree;
    private int _itemTreeRevision = -1;

    /// <summary>
    /// This player's items for the session (<see cref="LootSession"/>), or null for a <see cref="PlayerId"/> below 1, which
    /// holds no items.
    /// </summary>
    public PlayerItems? Items => PlayerId >= 1 ? LootSession.For(PlayerId) : null;

    /// <summary>
    /// R was pressed on this physics tick (a pick-up command in the input frame; none while a panel holds the input gate). Read by
    /// <see cref="GroundDrops"/>, which decides it on this tick; it never reaches the motor, so it interrupts nothing.
    /// </summary>
    public bool PickUpPressed
    {
        get
        {
            if (_input is null) return false;
            foreach (var press in _input.Frame.Presses)
                if (press.Kind == CommandKind.PickUp) return true;
            return false;
        }
    }

    /// <summary>Whether a pick-up press counts now: in any state but dead or floored (knocked down).</summary>
    public bool CanPickUp => Life.IsLiving && _motor.State is not (MotorState.Dead or MotorState.KnockedDown);

    /// <summary>
    /// The equipped items' and the rune board's capped totals (<see cref="ItemTuning.Capped(ItemStats, RuneBoardEffects, int)"/>) as of the last
    /// <see cref="SyncItems"/>: skill numbers, max MP and the Wrath roll's ends. Basic attacks don't take them.
    /// </summary>
    public ItemTotals ItemTotals { get; private set; } = ItemTotals.None;

    /// <summary>The perfect-guard Wrath roll's range now: the data's, with the learned passives' and the items' ends, under the item caps.</summary>
    public (int Min, int Max) PerfectGuardRange => _skillProgress is { } progress
        ? LootSession.Current.Catalog.Tuning.PerfectGuardRoll(progress.Wrath.Gauge.Tuning, Passives, ItemTotals.Stats)
        : (0, 0);

    /// <summary>Whether the item caps cut each end of <see cref="PerfectGuardRange"/> (<see cref="ItemTuning.PerfectGuardRollCapped"/>).</summary>
    public (bool Low, bool High) PerfectGuardRangeCapped => _skillProgress is { } progress
        ? LootSession.Current.Catalog.Tuning.PerfectGuardRollCapped(progress.Wrath.Gauge.Tuning, Passives, ItemTotals.Stats)
        : (false, false);

    /// <summary>
    /// Takes up equipment and rune board changes since the last call (a new <see cref="Equipment.Revision"/> or
    /// <see cref="RuneBoard.Revision"/>, a tree change, or a level that changes what worn items and placed runes add): the
    /// capped totals go into the use snapshot (<see cref="SkillTree.SetEffects"/>), the counted runes' hit changes into the
    /// resolve step (<see cref="SkillTree.SetRunes"/>, with a hitbox for each new rune hit), the MP pool's item channel
    /// (<see cref="MpPool.SetItemMax"/>, which never raises current MP) and the Wrath roll. Called at the start of every tick
    /// and right after every equipment or board change.
    /// </summary>
    public void SyncItems()
    {
        ItemSyncsOutsideTick++;
        ApplyItems();
    }

    /// <summary>
    /// <see cref="SyncItems"/> calls from outside this player's own tick, body build and run start: the windows' and the request
    /// glue's (after a change), and the dev console's. A window left open with no change adds none.
    /// </summary>
    public int ItemSyncsOutsideTick { get; private set; }

    private void ApplyItems()
    {
        if (_skillProgress is not { } progress || Items is not { } items)
        {
            ItemTotals = ItemTotals.None;
            return;
        }
        var equipment = items.Equipment;
        var board = items.RuneBoard;
        equipment.SetLevel(progress.Level.Level);
        board.SetLevel(progress.Level.Level);
        var tree = progress.Tree;
        if (ReferenceEquals(equipment, _itemEquipment) && equipment.Revision == _itemEquipmentRevision
            && ReferenceEquals(board, _itemBoard) && board.Revision == _itemBoardRevision
            && ReferenceEquals(tree, _itemTree) && tree.Revision == _itemTreeRevision && progress.ItemMaxSet) return;
        var mp = progress.User.Mp;
        // Gear and the board go through one Capped call, so their percents share the caps and SetEffects has one source.
        var runes = board.Effects(tree.IsLearned);
        ItemTotals = LootSession.Current.Catalog.Tuning.Capped(equipment.Effects, runes, mp.Tuning.MaxMp);
        tree.SetEffects(ItemTotals.SkillEffects);
        tree.SetRunes(LootSession.RuneSkills.For(runes));
        RegisterRuneHitboxes();
        mp.SetItemMax(ItemTotals.Stats.MaxMp);
        if (!progress.ItemMaxSet)
        {
            progress.ItemMaxSet = true;
            mp.Refill();
        }
        _itemEquipment = equipment;
        _itemEquipmentRevision = equipment.Revision;
        _itemBoard = board;
        _itemBoardRevision = board.Revision;
        _itemTree = tree;
        _itemTreeRevision = tree.Revision;
    }

    /// <summary>Landed hits that started a flinch.</summary>
    public int Flinches { get; private set; }

    /// <summary>Landed hits that floored the player.</summary>
    public int Knockdowns { get; private set; }

    /// <summary>World (physics) tick of the latest hit that started a flinch or a knockdown, or -1.</summary>
    public long LastReactionTick { get; private set; } = -1;

    /// <summary>Received-hit freeze ticks the latest landed hit added (after the freeze budget).</summary>
    public int LastReceivedFreezeTicks { get; private set; }

    /// <summary>Hits stopped by the guard (blocked or perfect guard).</summary>
    public int HitsGuarded { get; private set; }

    public int PerfectGuards { get; private set; }

    /// <summary>Total damage of the hits that landed (each capped at the HP left by the resolver).</summary>
    public int DamageTaken { get; private set; }

    public int HitsTaken { get; private set; }

    /// <summary>Hits ignored because of the invulnerable window or god mode, or stopped by the guard.</summary>
    public int HitsAvoided { get; private set; }

    /// <summary>World (physics) tick of the latest resolved hit (taken or avoided), or -1.</summary>
    public long LastHitTick { get; private set; } = -1;

    public HitOutcome? LastHitOutcome { get; private set; }

    /// <summary>Problems found in the attack data at start (empty when the file was fine).</summary>
    public IReadOnlyList<string> AttackDataProblems { get; private set; } = [];

    /// <summary>Problems found in the skill data, the skill input timing, the MP data and the tree when the skills were built (empty when all was fine).</summary>
    public IReadOnlyList<string> SkillDataProblems { get; private set; } = [];

    /// <summary>This player's session skill progress (tree, skillbar, MP, cooldowns), or null before the motor is built.</summary>
    public PlayerSkills? SkillProgress => _skillProgress;

    /// <summary>Skill presses used up without firing (cooldown or MP short) since this player's skills were built; the HUD's "not ready" cue.</summary>
    public int SpentSkillPresses => _skillActions?.SpentPresses ?? 0;

    /// <summary>The skill of the latest spent press, or null before the first.</summary>
    public string? LastSpentSkillId => _skillActions?.LastSpentSkillId;

    /// <summary>The learned movement skill a long W+Shift becomes, or null.</summary>
    public string? MovementSkillId => _skillActions?.MovementSkillId;

    /// <summary>The skill input timing in use, after the long-press check against this player's L1 and dodge.</summary>
    public SkillInputTuning SkillInputTuning => _skillActions?.Input.Tuning ?? new SkillInputTuning();

    /// <summary>Resolved hits of this player's attacks that landed (outcome Hit).</summary>
    public int HitsDealt { get; private set; }

    public int DamageDealt { get; private set; }

    /// <summary>The latest resolved hit of this player's attacks (landed or avoided), or null.</summary>
    public HitEvent? LastHitDealt { get; private set; }

    /// <summary>Raised for every resolved hit of this player's attacks.</summary>
    public event Action<HitEvent>? HitDealt;

    /// <summary>Raised for every resolved hit, with the damage dealt (0 when avoided).</summary>
    public event Action<HitOutcome, int>? HitReceived;

    /// <summary>The locally controlled player (the one a <see cref="PlayerInput"/> drives), or null.</summary>
    public static PlayerController? Local { get; private set; }

    /// <summary>Raised after <see cref="Teleport"/>, so followers (the camera) can snap.</summary>
    public event Action? Teleported;

    public override void _Ready()
    {
        AddToGroup(Group);
        if (PlayerId < 1) GD.PushWarning($"[player] {Name}: PlayerId {PlayerId} is below 1; this player holds no items and is left out of the run");
        else if (!EntityIdAuthority.IsPlayerIdUsable(PlayerId))
            GD.PushWarning($"[player] {Name}: PlayerId {PlayerId} is above {EntityIdAuthority.MaxPlayerId}; this player is left out of the run");
        _input = GetNodeOrNull<PlayerInput>(PlayerInputPath);
        if (_input is null)
        {
            GD.PushError($"[player] {Name}: no PlayerInput at '{PlayerInputPath}'; the player can't move");
            SetPhysicsProcess(false);
        }
        else
        {
            Local = this;
            _input.BufferCleared += DropPendingGuardPress;
        }
        _visual = GetNodeOrNull<Node3D>(VisualPath);
        _bodyMeshes.Clear();
        if (_visual is not null) CollectMeshes(_visual);
        AddSuperArmorCue();

        var sword = GetNodeOrNull<Node3D>(WeaponSocketPath);
        var shield = GetNodeOrNull<Node3D>(ShieldSocketPath);
        _shieldSocket = shield;
        _shieldInHand = shield?.Transform ?? Transform3D.Identity;
        _swing = new AttackSwing(sword, shield);
        _guardPose = new GuardPose(shield);
        _holsterPose = new HolsterPose(sword, shield);
        if (_input is null) return;
        // The attack buffer is cut to the input buffer's window, which PlayerInput sets up in its own _Ready.
        if (_input.IsNodeReady()) BuildMotor();
        else _input.Connect(Node.SignalName.Ready, Callable.From(BuildMotor), (uint)ConnectFlags.OneShot);
    }

    public override void _EnterTree()
    {
        UseEntityId(Entities.EnterPlayer(this));
        if (HitPipeline.Instance is { } pipeline) pipeline.HitResolved += OnHitResolved;
        RunState.Started += OnRunStarted;
        // On first entry _Ready sets it (the input is found there); this restores it when the player re-enters the tree.
        if (_input is not null)
        {
            Local = this;
            _input.BufferCleared += DropPendingGuardPress;
        }
    }

    public override void _ExitTree()
    {
        if (HitPipeline.Instance is { } pipeline) pipeline.HitResolved -= OnHitResolved;
        RunState.Started -= OnRunStarted;
        // Not EndPassThrough: siblings may already be out of the tree, so their positions can't be read.
        foreach (var pushed in _pushedByMovementSkill) DropCollisionException(pushed.Body);
        _pushedByMovementSkill.Clear();
        foreach (var body in _separatingFromMovementSkill) DropCollisionException(body);
        _separatingFromMovementSkill.Clear();
        if (Local == this) Local = null;
        if (_input is not null) _input.BufferCleared -= DropPendingGuardPress;
        Entities.ExitPlayer(this, EntityId);
    }

    /// <summary>A Q press kept through hit-stop is a buffered press too: clearing the input buffer drops it.</summary>
    private void DropPendingGuardPress() => _pendingGuardPressTick = -1;

    /// <summary>
    /// A run this player takes part in starts: the Wrath gauge starts empty and any buff ends, and MP is refilled when the MP
    /// data says so (with the equipped items' max), so gear equipped just before doesn't start the run below max. A dead
    /// player gets no refill, as in the boss-room refill.
    /// </summary>
    private void OnRunStarted(Ashgate.Combat.Run.RunTracker run)
    {
        if (run.StatsOf(EntityId) is null || _skillProgress is not { } progress) return;
        progress.Wrath.OnRunStart();
        SyncWrath();
        ApplyItems();
        if (Life.IsLiving && progress.User.Mp is { Tuning.RefillOnRunStart: true } mp) mp.Refill();
    }

    private void BuildMotor()
    {
        var input = _input!;
        var tuning = ReadTuning().Sanitized(out var problems);
        if (DodgeFrames is null) GD.PushWarning($"[player] {Name}: no DodgeFrames resource; using the default dodge frame data");
        var dodge = (DodgeFrames?.ToTuning() ?? new DodgeTuning()).Sanitized(out var dodgeProblems);
        foreach (var p in problems) GD.PushWarning($"[player] {Name}: {p}");
        foreach (var p in dodgeProblems) GD.PushWarning($"[player] {Name}: dodge {p}");
        if (GuardFrames is null) GD.PushWarning($"[player] {Name}: no GuardFrames resource; using the default guard data");
        var guard = (GuardFrames?.ToTuning() ?? new GuardTuning()).Sanitized(out var guardProblems);
        foreach (var p in guardProblems) GD.PushWarning($"[player] {Name}: guard {p}");
        if (Reactions is null) GD.PushWarning($"[player] {Name}: no Reactions resource; using the default hit reactions");
        var reactions = (Reactions?.ToTuning() ?? new ReactionTuning()).Sanitized(out var reactionProblems);
        foreach (var p in reactionProblems) GD.PushWarning($"[player] {Name}: reactions {p}");
        if (ReceivedFreezeBudget is null) GD.PushWarning($"[player] {Name}: no ReceivedFreezeBudget resource; using the default freeze budget");
        var budget = (ReceivedFreezeBudget?.ToBudget() ?? new Ashgate.Combat.Timing.FreezeBudget()).Sanitized(out var budgetProblems);
        foreach (var p in budgetProblems) GD.PushWarning($"[player] {Name}: freeze budget {p}");
        input.Clock.HitStop.Budget = budget;
        if (LifeData is null) GD.PushWarning($"[player] {Name}: no LifeData resource; using the default HP and revives");
        UseLife(LifeData?.ToTuning() ?? new PlayerLifeTuning());

        var attackProblems = new List<string>();
        if (Attacks is null) attackProblems.Add("no Attacks resource; using the default chains");
        var raw = Attacks?.ToTuning(attackProblems) ?? new AttackChainTuning();
        var attacks = raw.Sanitized(out var sanitizeProblems, input.Buffer.WindowTicks);
        attackProblems.AddRange(sanitizeProblems);
        foreach (var p in attackProblems) GD.PushWarning($"[player] {Name}: attacks: {p}");
        AttackDataProblems = attackProblems;

        _motor = new CharacterMotor(tuning, Rotation.Y, dodge, attacks, guard, reactions);
        input.HoldsPressAge = () => _motor.IsReacting;
        _actions = new BufferedMotorActions(input.Buffer, tuning.JumpBufferTicks, dodge.BufferTicks);
        BuildSkills(attacks, dodge);
        ApplyLevelGains();
        // A sequence's last click stays unconsumed for the skill buffer, though it waits as a basic attack only for the click buffer.
        _attackActions = new BufferedAttackActions(input.Buffer, attacks.BufferTicks, _skillActions!.Input.Tuning.BufferTicks);
        _launchActions = new BufferedLaunchActions(input.Buffer, attacks.BufferTicks);
        _downAttackActions = new BufferedDownAttackActions(input.Buffer, attacks.BufferTicks);
        BuildHitboxes(attacks);
        _motorBuilt = true;
        MatchRun();
        if (StartsDead && Life.IsLiving) ArriveDead();
    }

    /// <summary>
    /// Set before the player enters the tree: it starts dead where it stands (a networked dungeon holding it dead or out on a reconnect),
    /// with the revive panel offered as after any death; showing the dungeon's count and out state is the server's revives' work.
    /// </summary>
    public bool StartsDead { get; set; }

    private void ArriveDead()
    {
        var life = Life.TakeDamage(Life.Hp, WorldClock.Tick, RunState.Current);
        if ((life & LifeEvents.Died) != 0) OnDied((life & LifeEvents.Out) != 0);
    }

    /// <summary>
    /// The skill actions from this player's session record (<see cref="SkillSession"/>): its skills, tree, skillbar and
    /// MP and cooldowns, with the skill input timing checked against <paramref name="attacks"/>' L1 and the dodge.
    /// </summary>
    private void BuildSkills(AttackChainTuning attacks, DodgeTuning dodge)
    {
        var input = _input!;
        var catalog = SkillCatalog.Current;
        var progress = SkillSession.For(PlayerId);
        _skillProgress = progress;
        var problems = new List<string>(catalog.Problems);
        var timing = catalog.Input.Checked(attacks.Left[0], dodge, out var timingProblems);
        problems.AddRange(timingProblems.ConvertAll(p => $"skill input: {p}"));
        if (timing.BufferTicks > input.Buffer.WindowTicks)
            problems.Add($"skill input: {nameof(SkillInputTuning.BufferTicks)} {timing.BufferTicks} is longer than the input buffer window {input.Buffer.WindowTicks}; presses count for {input.Buffer.WindowTicks}");
        var skillInput = new SkillInput(progress.Skills, ResolveSkill, timing);
        problems.AddRange(skillInput.Problems.Select(p => $"skill input: {p}"));
        problems.AddRange(progress.Problems);
        var launch = progress.Find(LaunchSkillId) is null ? null : LaunchSkillId;
        if (launch is null) problems.Add($"no skill '{LaunchSkillId}' to launch with; S+LMB on the ground is a plain click");
        // The class's movement skill (the shield charge), which a long forward dodge becomes once it is learned.
        var movement = progress.Skills.Where(s => s.Role == SkillRole.Movement).Select(s => s.Id).ToList();
        if (movement.Count > 1) problems.Add($"more than one movement skill ({string.Join(", ", movement)}); a long dodge becomes '{movement[0]}'");
        foreach (var p in problems.Skip(catalog.Problems.Count)) GD.PushWarning($"[player] {Name}: {p}");
        SkillDataProblems = problems;
        _skillActions = new BufferedSkillActions(input.Buffer, skillInput, progress.User, progress.Bar.SkillAt, launch,
            wrathFull: () => progress.Wrath.Gauge.IsFull, movementSkillId: movement.FirstOrDefault());
        progress.Wrath.OnNewBody();
        SyncPassives();
        ApplyItems();
        SyncWrath();
    }

    private ResolvedSkill? ResolveSkill(string id) => _skillProgress is { } p && p.Tree.TryResolve(id, out var skill) ? skill : null;

    /// <summary>
    /// Picks up this player's session record again after it was replaced (<see cref="SkillSession.Replace"/>, scenarios),
    /// rebuilding the skill actions and the skill hitboxes. Call it while no skill runs.
    /// </summary>
    public void ReloadSkills()
    {
        if (_input is null) return;
        CancelHitboxes();
        BuildSkills(_motor.Chain.Tuning, _motor.Dodge);
        BuildSkillHitboxes();
        ApplyLevelGains();
    }

    /// <summary>
    /// One hitbox per chain step (ground and aerial), one each for the down attack and the slam, each <see cref="AttackSpec"/>
    /// from the attack data; and one per hit each of the class's skills defines (<see cref="BuildSkillHitboxes"/>).
    /// </summary>
    private void BuildHitboxes(AttackChainTuning attacks)
    {
        foreach (var box in _hitboxes.Values) box.QueueFree();
        _hitboxes.Clear();
        _downAttackHitbox?.QueueFree();
        foreach (var box in _airHitboxes) box.QueueFree();
        _airHitboxes.Clear();
        _slamHitbox?.QueueFree();
        for (var i = 0; i < attacks.Air.Count; i++)
            _airHitboxes.Add(AddHitbox($"HitboxA{i + 1}", AirAttackId(i + 1), attacks.Air[i], AttackKind.Basic));
        _slamHitbox = AddHitbox("HitboxSlam", SlamAttackId, attacks.Slam, AttackKind.Slam);
        foreach (var button in new[] { AttackButton.Left, AttackButton.Right })
        {
            var chain = attacks.ChainOf(button);
            for (var i = 0; i < chain.Count; i++)
            {
                var step = new ChainStep(button, i + 1);
                _hitboxes[step] = AddHitbox($"Hitbox{StepName(step)}", AttackId(step), chain[i], AttackKind.Basic);
            }
        }
        _downAttackHitbox = AddHitbox("HitboxDownAttack", DownAttackId, attacks.DownAttack, AttackKind.DownAttack);
        BuildSkillHitboxes();
    }

    /// <summary>A skill hit's hitbox and the gameplay tick it was last stepped on.</summary>
    private sealed class SkillHitbox(Hitbox box)
    {
        public Hitbox Box { get; } = box;

        public long SteppedTick { get; set; } = long.MinValue;
    }

    /// <summary>
    /// One hitbox per hit each of the player's class skills defines (<see cref="SkillData.HitDefinitions"/>), registering
    /// the hit as the data defines it under its attack id. Ranks, picks and effects don't change them: each use sets its
    /// own numbers and box when it starts (<see cref="SetUpUse"/>).
    /// </summary>
    private void BuildSkillHitboxes()
    {
        foreach (var slot in _skillHitboxes.Values)
        {
            slot.Box.Cancel();
            slot.Box.QueueFree();
        }
        _skillHitboxes.Clear();
        _setUpSkill = null;
        _skillHitboxesBuilt = false;
        if (_skillProgress is not { } progress) return;
        foreach (var skill in progress.Skills) RegisterSkillHits(skill);
        _skillHitboxesBuilt = true;
        RegisterRuneHitboxes();
    }

    private bool _skillHitboxesBuilt;

    /// <summary>
    /// A hitbox for each hit of the runed skills now in the tree (<see cref="SkillTree.Runes"/>) that has none yet: a rune's
    /// extra hits and a Mythic variant's hits have their own attack ids. Kept after the rune comes off (an unused box never opens).
    /// </summary>
    private void RegisterRuneHitboxes()
    {
        if (!_skillHitboxesBuilt || _skillProgress is not { } progress) return;
        foreach (var runed in progress.Tree.Runes.Values) RegisterSkillHits(runed);
    }

    private void RegisterSkillHits(SkillData skill)
    {
        foreach (var hit in skill.HitDefinitions())
            if (!_skillHitboxes.ContainsKey(hit.AttackId)) _skillHitboxes[hit.AttackId] = new SkillHitbox(AddSkillHitbox(hit, skill.HasRun && hit.AttackId == skill.RunBlastId));
    }

    /// <summary>
    /// Sets each hitbox of <paramref name="use"/>'s hits to that use's numbers and box, before any of them opens. A side
    /// long press's data places its boxes on its sequence's side; a use toward the other side mirrors them (X flipped).
    /// </summary>
    private void SetUpUse(ResolvedSkill use, Direction side)
    {
        var dataSide = use.Data.Sequence?.Steps[^1].Direction;
        var mirror = side is Direction.Left or Direction.Right && dataSide is Direction.Left or Direction.Right && side != dataSide;
        foreach (var hit in use.RunBlast is { } blast ? use.Hits.Append(blast) : use.Hits)
        {
            if (!_skillHitboxes.TryGetValue(hit.AttackId, out var slot)) continue;
            var size = ToGodot(hit.Hit.HitboxSize);
            var centre = ToGodot(hit.Hit.HitboxOffset);
            if (mirror) centre.X = -centre.X;
            // Hitbox.Offset is the box's bottom centre; the data gives its centre.
            slot.Box.SetUse(hit.Spec, size, centre - new Vector3(0, size.Y / 2, 0));
        }
    }

    private Hitbox AddSkillHitbox(ResolvedSkillHit hit, bool runBlast)
    {
        var spec = hit.Spec;
        var size = ToGodot(hit.Hit.HitboxSize);
        var box = new Hitbox
        {
            Name = $"HitboxSkill_{hit.AttackId.Replace('.', '_')}",
            AttackId = spec.Id,
            Spec = spec,
            Damage = spec.Damage,
            GuardBreak = spec.GuardBreak,
            Kind = spec.Kind,
            Size = size,
            // Hitbox.Offset is the box's bottom centre; the data gives its centre.
            Offset = ToGodot(hit.Hit.HitboxOffset) - new Vector3(0, size.Y / 2, 0),
            Attacker = this,
            Team = Team,
            HitStopTicks = spec.Reaction.HitStopTicks,
            KnockbackDistance = spec.Reaction.KnockbackDistance,
            KnockbackTicks = spec.Reaction.KnockbackTicks,
            Reaches = runBlast ? InRunBlastSight : null,
            Claimed = runBlast ? OnRunBlastClaimed : null,
        };
        AddChild(box);
        return box;
    }

    /// <summary>A run blast skips a target with static world (a wall, a pillar) between the player's centre and the target's.</summary>
    private bool InRunBlastSight(Hurtbox target)
    {
        var from = GetNodeOrNull<Hurtbox>("Hurtbox")?.Centre ?? GlobalPosition + Vector3.Up;
        using var query = PhysicsRayQueryParameters3D.Create(from, target.Centre, StaticWorldLayers);
        return GetWorld3D().DirectSpaceState.IntersectRay(query).Count == 0;
    }

    // Keeps the first claim until a blast moves the body, so later blasts on an unmovable one don't restart its stall count.
    private void OnRunBlastClaimed(Hurtbox target)
    {
        var id = target.TargetId;
        if (_runBlastReached.TryGetValue(id, out var first) && !(_runBlastMoved.TryGetValue(id, out var moved) && moved >= first)) return;
        _runBlastReached[id] = WorldClock.Tick;
    }

    /// <summary>The hitbox of a skill hit's attack id (<c>warrior.launcher.h1</c>), or null when that hit has none.</summary>
    public Hitbox? SkillHitboxOf(string attackId) => _skillHitboxes.TryGetValue(attackId, out var slot) ? slot.Box : null;

    /// <summary>The attack ids that have a skill hitbox now.</summary>
    public IReadOnlyCollection<string> SkillHitboxIds => _skillHitboxes.Keys;

    private Hitbox AddHitbox(string name, string attackId, AttackData data, AttackKind kind)
    {
        var size = ToGodot(data.HitboxSize);
        var box = new Hitbox
        {
            Name = name,
            AttackId = attackId,
            Damage = data.Damage,
            Kind = kind,
            Size = size,
            // Hitbox.Offset is the box's bottom centre; the data gives its centre.
            Offset = ToGodot(data.HitboxOffset) - new Vector3(0, size.Y / 2, 0),
            Attacker = this,
            Team = Team,
            HitStopTicks = data.HitStopTicks,
            KnockbackDistance = data.KnockbackDistance,
            KnockbackTicks = data.KnockbackTicks,
        };
        AddChild(box);
        return box;
    }

    public override void _PhysicsProcess(double delta)
    {
        var input = _input!;
        var frame = input.Frame;
        // A Q press made while the clock is paused (hit-stop) is kept for the next step, with the world tick it was made on.
        if (CombatAllowed && GuardPressed(frame) && _pendingGuardPressTick < 0) _pendingGuardPressTick = WorldClock.Tick;
        ApplyLevelGains();
        // Every world tick, hit-stop included: a freeze can't stretch the revive window.
        Life.Step();
        // Picks up tree changes since the last tick that no caller synced, before any hit this tick reads the HP.
        SyncPassives();
        ApplyItems();
        SyncWrath();
        UpdateReviveCue();
        // One motor step per gameplay tick: none while the clock is paused.
        if (input.Tick == _lastStepTick)
        {
            LastEvents = MotorEvents.None;
            return;
        }
        _lastStepTick = input.Tick;
        var guardPressTick = _pendingGuardPressTick;
        _pendingGuardPressTick = -1;
        var actions = _actions!;
        var attacks = _attackActions!;
        var launches = _launchActions!;
        var downAttacks = _downAttackActions!;
        var skills = _skillActions!;
        actions.Now = input.BufferTick;
        attacks.Now = input.BufferTick;
        launches.Now = input.BufferTick;
        downAttacks.Now = input.BufferTick;
        skills.Now = input.BufferTick;
        // A click, skill key, F or H buffered just before the menu or console opened must not fire behind it or after it closes.
        if (!input.Active)
        {
            attacks.DropAttacks();
            skills.DropKeys();
            downAttacks.DropDownAttacks();
            actions.DropHolster();
        }
        else if (!CombatAllowed)
        {
            attacks.DropAttacks();
            skills.DropKeys();
            downAttacks.DropDownAttacks();
        }
        var actionsHeld = WorldClock.Tick < _actionsHeldUntil;
        if (actionsHeld)
        {
            attacks.DropAttacks();
            skills.DropKeys();
            downAttacks.DropDownAttacks();
        }
        if (WorldClock.Tick < _dodgesHeldUntil) input.Buffer.ConsumeAll(c => c.Kind == CommandKind.Dodge);
        StandsOnFloor = BodyContacts.StandsOnFloor(this, TrainingDummy.EnemiesLayer);
        FloorDistance = StandsOnFloor ? 0f : MeasureFloorDistance();
        var onEnemy = BodyContacts.RestsOn(this, TrainingDummy.EnemiesLayer, out var away);
        var enemyPush = onEnemy ? new System.Numerics.Vector2(away.X, away.Z) * SlideOffEnemySpeed : System.Numerics.Vector2.Zero;
        // Without combat no hold starts a guard or a long press (the W+Shift charge included).
        var combat = CombatAllowed;
        var holds = combat && !actionsHeld;
        LastEvents = _motor.Step(
            new MotorInput(frame.Move, frame.CameraYaw, frame.IsHeld(HeldButtons.Jump), combat && frame.IsHeld(HeldButtons.Guard), guardPressTick >= 0, FloorDistance,
                onEnemy, enemyPush, holds && frame.IsHeld(HeldButtons.AttackLeft), combat && frame.IsHeld(HeldButtons.Dodge), holds ? frame.HeldSkillSlots : 0),
            StandsOnFloor,
            actions,
            (float)delta,
            attacks,
            launches,
            downAttacks,
            skills);
        if ((LastEvents & MotorEvents.FreshGuardPress) != 0) FreshGuardPressTick = guardPressTick;
        StepWrath();
        if ((LastEvents & MotorEvents.SkillStarted) != 0)
        {
            SkillStartTick = WorldClock.Tick;
            _unmovedByMovementSkill.Clear();
            EndPassThrough();
        }
        if (_pushedByMovementSkill.Count > 0 && (_motor.Chain.Skill?.Data.Role != SkillRole.Movement || _motor.SkillMovesHalted)) EndPassThrough();
        if ((LastEvents & (MotorEvents.AttackStarted | MotorEvents.GuardStarted | MotorEvents.DodgeStarted)) != 0
            && Life.EndInvulnerabilityOnAction()) UpdateReviveCue();
        DropPinnedFromPassThrough();
        DropSeparatedExceptions();
        // Before the ledge and enemy probes, so they test the velocity the move will actually use.
        var guarded = NotDeeperIntoSeparating(ToGodot(_motor.Velocity));
        if (guarded != ToGodot(_motor.Velocity)) _motor.SyncVelocity(new System.Numerics.Vector3(guarded.X, guarded.Y, guarded.Z));
        if (StandsOnFloor && _motor.State == MotorState.Attacking && !FloorAhead(_motor.Velocity, (float)delta))
        {
            // The movement skill's run ends at a ledge; any other attack motion only stops for this tick.
            if (_motor.IsRunning) _motor.HaltAtLedge();
            else _motor.StopAttackMotion();
        }
        // The movement skill pushes enemies aside and halts on its own; every other attack stops at an enemy.
        if (_motor.State == MotorState.Attacking && _motor.Chain.Skill?.Data.Role != SkillRole.Movement && EnemyAhead(_motor.Velocity, (float)delta))
            _motor.StopAttackMotion();
        // A block's pushback never carries the guard off a ledge.
        var push = _motor.PushbackVelocity;
        if (StandsOnFloor && push != System.Numerics.Vector2.Zero && !FloorAhead(new System.Numerics.Vector3(push.X, 0, push.Y), (float)delta))
            _motor.CancelPushback();

        Velocity = NotDeeperIntoSeparating(ToGodot(_motor.Velocity));
        var before = GlobalPosition;
        MoveAndSlide();
        var facingNow = MoveMath.ToWorld(new System.Numerics.Vector2(0, 1), _motor.Yaw);
        _motor.TrackRunProgress((GlobalPosition - before).Dot(new Vector3(facingNow.X, 0, facingNow.Y)), RunBlocked());
        BodyContacts.SlideOff(this, TrainingDummy.EnemiesLayer, SlideOffEnemySpeed);
        _motor.SyncVelocity(new System.Numerics.Vector3(Velocity.X, Velocity.Y, Velocity.Z));
        // Running head on into an enemy the movement skill already hit without moving it (an armored heavy, a boss) stops it there.
        if (_motor.Chain.Skill?.Data.Role == SkillRole.Movement && !_motor.SkillMovesHalted && _unmovedByMovementSkill.Count > 0)
        {
            var facing = MoveMath.ToWorld(new System.Numerics.Vector2(0, 1), _motor.Yaw);
            if (BodyContacts.RanInto(this, TrainingDummy.EnemiesLayer, new Vector3(facing.X, 0, facing.Y), MovementSkillStopContactCos, _unmovedByMovementSkill))
                _motor.HaltSkillMoves();
        }
        Rotation = new Vector3(0, _motor.Yaw, 0);
        StepHitboxes();
        UpdateVisual();
    }

    private static bool GuardPressed(InputFrame frame)
    {
        foreach (var press in frame.Presses)
            if (press.Kind == CommandKind.Guard) return true;
        return false;
    }

    /// <summary>
    /// Whether there is floor just past where <paramref name="velocity"/> takes the
    /// body this tick, so an attack's lunge or drift and a block's pushback stop at
    /// a ledge. Dodges and runs don't ask (they may leave ledges).
    /// </summary>
    private bool FloorAhead(System.Numerics.Vector3 velocity, float delta)
    {
        var step = new Vector3(velocity.X, 0, velocity.Z) * delta;
        var length = step.Length();
        if (length < 1e-5f) return true;
        var ahead = GlobalPosition + step / length * (length + LedgeProbeMargin);
        using var query = PhysicsRayQueryParameters3D.Create(ahead + Vector3.Up * LedgeProbeDepth, ahead + Vector3.Down * LedgeProbeDepth, LedgeProbeMask);
        return GetWorld3D().DirectSpaceState.IntersectRay(query).Count > 0;
    }

    private const int EnemyProbeContacts = 4;

    /// <summary>
    /// Whether this tick's horizontal <paramref name="velocity"/> would run the body into an enemy, so an attack's lunge
    /// or drift ends at the enemy instead of sliding around it and past its own hitbox.
    /// </summary>
    private bool EnemyAhead(System.Numerics.Vector3 velocity, float delta)
    {
        var step = new Vector3(velocity.X, 0, velocity.Z) * delta;
        if (step.LengthSquared() < 1e-10f) return false;
        using var collision = new KinematicCollision3D();
        // Several contacts, so a wall or ally touched on the same tick can't hide the enemy.
        if (!TestMove(GlobalTransform, step, collision, maxCollisions: EnemyProbeContacts)) return false;
        for (var i = 0; i < collision.GetCollisionCount(); i++)
            if (collision.GetCollider(i) is CollisionObject3D body && (body.CollisionLayer & TrainingDummy.EnemiesLayer) != 0) return true;
        return false;
    }

    /// <summary>
    /// Height of the feet above the floor (<see cref="LedgeProbeMask"/>) or an enemy straight below, infinity when
    /// neither is within <see cref="FloorProbeRange"/>. Enemies count, so a slam can't start from on top of one.
    /// </summary>
    private float MeasureFloorDistance()
    {
        // From a little above the feet, so a body resting on a surface still finds it.
        var from = GlobalPosition + Vector3.Up * 0.05f;
        using var query = PhysicsRayQueryParameters3D.Create(from, from + Vector3.Down * FloorProbeRange, LedgeProbeMask | TrainingDummy.EnemiesLayer);
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
        return hit.Count > 0 ? MathF.Max(0f, GlobalPosition.Y - hit["position"].AsVector3().Y) : float.PositiveInfinity;
    }

    /// <summary>The attack id the resolver knows aerial step <paramref name="step"/> (1-based) by, for example <c>warrior.A1</c>.</summary>
    public string AirAttackId(int step) => $"{AttackIdPrefix}.A{step}";

    /// <summary>The hitbox of aerial step <paramref name="step"/> (1-based), or null when there is no such step.</summary>
    public Hitbox? AirHitboxOf(int step) => step >= 1 && step <= _airHitboxes.Count ? _airHitboxes[step - 1] : null;

    /// <summary>The attack id the resolver knows the air slam by (<c>warrior.slam</c>).</summary>
    public string SlamAttackId => $"{AttackIdPrefix}.slam";

    /// <summary>The air slam's hitbox (null before the motor is built).</summary>
    public Hitbox? SlamHitbox => _slamHitbox;

    /// <summary>The attack id the resolver knows <paramref name="step"/> by, for example <c>warrior.L1</c>.</summary>
    public string AttackId(ChainStep step) => $"{AttackIdPrefix}.{StepName(step)}";

    /// <summary>The hitbox of <paramref name="step"/>, or null when the chain has no such step.</summary>
    public Hitbox? HitboxOf(ChainStep step) => _hitboxes.GetValueOrDefault(step);

    /// <summary>The attack id the resolver knows the launch skill's first hit by (<c>warrior.launcher.h1</c>), the same at every rank and pick.</summary>
    public string LauncherAttackId => SkillData.HitId(LaunchSkillId, 1);

    /// <summary>The launch skill at its current rank and picks (the next launcher's), or null when there is none.</summary>
    public ResolvedSkill? LaunchSkill => ResolveSkill(LaunchSkillId);

    /// <summary>The hitbox of <see cref="LauncherAttackId"/> (null before the motor is built).</summary>
    public Hitbox? LauncherHitbox => SkillHitboxOf(LauncherAttackId);

    /// <summary>The attack id the resolver knows the down attack by (<c>warrior.down_attack</c>).</summary>
    public string DownAttackId => $"{AttackIdPrefix}.down_attack";

    public static string StepName(ChainStep step) => $"{(step.Button == AttackButton.Left ? "L" : "R")}{step.Step}";

    /// <summary>
    /// Live during the current attack's active ticks: switched on on its first
    /// active tick and stepped once per gameplay tick, so a paused clock keeps
    /// it live for its remaining ticks. Any other live hitbox is switched off.
    /// </summary>
    private void StepHitboxes()
    {
        var chain = _motor.Chain;
        foreach (var (step, box) in _hitboxes) StepHitbox(box, chain.Step == step);
        if (_downAttackHitbox is { } down) StepHitbox(down, chain.IsDownAttack);
        for (var i = 0; i < _airHitboxes.Count; i++) StepHitbox(_airHitboxes[i], chain.AirStep == i + 1);
        if (_slamHitbox is { } slam) StepHitbox(slam, chain.IsSlam);
        StepSkillHitboxes();
    }

    /// <summary>
    /// Each hit of the running skill has its own hitbox and activation, switched on on the first tick of the hit's own
    /// window and live through it (<see cref="AttackChain.IsSkillHitLive"/>); a later hit can hit the same target again.
    /// Every other skill hitbox is switched off. When a use starts, its hitboxes first take that use's numbers and boxes.
    /// </summary>
    private void StepSkillHitboxes()
    {
        var chain = _motor.Chain;
        var tick = _lastStepTick;
        var side = _motor.SkillSide;
        if (!ReferenceEquals(chain.Skill, _setUpSkill) || side != _setUpSide)
        {
            _setUpSkill = chain.Skill;
            _setUpSide = side;
            if (chain.Skill is { } started) SetUpUse(started, side);
        }
        if (chain.Skill is { } skill)
        {
            for (var i = 0; i < skill.Hits.Count; i++)
            {
                if (!_skillHitboxes.TryGetValue(skill.Hits[i].AttackId, out var slot)) continue;
                var window = skill.Hits[i].Hit.Window;
                var live = chain.IsSkillHitLive(i);
                if (live && chain.Tick == window.Start) slot.Box.Activate(window.End - window.Start + 1);
                if (!slot.Box.IsActive) continue;
                slot.SteppedTick = tick;
                if (live) slot.Box.Step();
                else slot.Box.Cancel();
            }
            // Each run blast is a new activation (the motor says when), live for its window counted from the blast's start.
            if (_motor.IsRunning && skill.RunBlast is { } blast && _skillHitboxes.TryGetValue(blast.AttackId, out var blastSlot))
            {
                var live = _motor.IsRunBlastLive;
                if (_motor.RunBlastStartsNow)
                {
                    blastSlot.Box.Activate(blast.Hit.Window.End - blast.Hit.Window.Start + 1);
                    ShowRunBlastCue(blast.Hit);
                }
                if (blastSlot.Box.IsActive)
                {
                    blastSlot.SteppedTick = tick;
                    if (live) blastSlot.Box.Step();
                    else blastSlot.Box.Cancel();
                }
            }
        }
        foreach (var slot in _skillHitboxes.Values)
            if (slot.SteppedTick != tick && slot.Box.IsActive) slot.Box.Cancel();
    }

    private void StepHitbox(Hitbox box, bool current)
    {
        var chain = _motor.Chain;
        var live = current && chain.Phase == AttackPhase.Active;
        if (live && chain.Tick == chain.Attack!.StartupTicks) box.Activate(chain.Attack.ActiveTicks);
        if (!box.IsActive) return;
        if (live) box.Step();
        else box.Cancel();
    }

    private void CancelHitboxes()
    {
        foreach (var box in _hitboxes.Values) box.Cancel();
        foreach (var slot in _skillHitboxes.Values) slot.Box.Cancel();
        _downAttackHitbox?.Cancel();
        foreach (var box in _airHitboxes) box.Cancel();
        _slamHitbox?.Cancel();
    }

    private void OnHitResolved(HitEvent hit)
    {
        if (hit.AttackerId != EntityId) return;
        if (hit.Outcome.Lands())
        {
            HitsDealt++;
            DamageDealt += hit.Damage;
            // The pipeline has already cut the event's damage to the HP the target lost (IHittable.LastHitHpLost).
            if (_skillProgress is { } progress) progress.Wrath.OnHitDealt(hit.Damage, !progress.NonFillingAttackIds.Contains(hit.AttackId));
        }
        LastHitDealt = hit;
        if (IsMovementSkillHit(hit))
        {
            if (!PushedBy(hit)) _unmovedByMovementSkill.Add(hit.TargetId);
            else if (Entities.Find(hit.TargetId) is PhysicsBody3D body)
            {
                // A later blast that moves it (its poise gave) means it no longer stops the run.
                _unmovedByMovementSkill.Remove(hit.TargetId);
                if (_motor.IsRunning) _runBlastMoved[hit.TargetId] = WorldClock.Tick;
                var pushed = new PushedBody(body, body.GlobalPosition, new Vector3(hit.Push.X, 0f, hit.Push.Y), hit.Reaction.KnockbackDistance,
                    Math.Max(1, hit.Reaction.KnockbackTicks));
                // A run blast pushing a body again is judged for pinning from where this push starts.
                var known = _pushedByMovementSkill.FindIndex(p => p.Body == body);
                if (known >= 0)
                {
                    _pushedByMovementSkill[known] = pushed;
                }
                else
                {
                    _separatingFromMovementSkill.Remove(body);
                    _pushedByMovementSkill.Add(pushed);
                    AddCollisionExceptionWith(body);
                    body.AddCollisionExceptionWith(this);
                }
            }
        }
        // One swing freezes its attacker once, on its first landed hit; later targets only freeze themselves.
        if (hit.StopsAttacker) StartHitStop(hit);
        HitDealt?.Invoke(hit);
    }

    /// <summary>Ends the pass-through; a body still overlapping the player keeps it until they separate (no depenetration pop).</summary>
    private void EndPassThrough()
    {
        foreach (var pushed in _pushedByMovementSkill)
        {
            if (Overlaps(pushed.Body)) _separatingFromMovementSkill.Add(pushed.Body);
            else DropCollisionException(pushed.Body);
        }
        _pushedByMovementSkill.Clear();
    }

    /// <summary>
    /// A pushed body that has barely moved (pinned against a wall) is no longer passed through: it counts as unmoved, so running
    /// head on into it halts the charge. One the player is already inside halts the charge at once and stays passable until they separate.
    /// </summary>
    private void DropPinnedFromPassThrough()
    {
        for (var i = _pushedByMovementSkill.Count - 1; i >= 0; i--)
        {
            var pushed = _pushedByMovementSkill[i];
            if (IsGone(pushed.Body))
            {
                _pushedByMovementSkill.RemoveAt(i);
                DropCollisionException(pushed.Body);
                continue;
            }
            if (DriveOf(pushed.Body) is not { } state) continue;
            var elapsed = Math.Min(pushed.Ticks, pushed.Ticks - state.DriveTicksLeft);
            if (elapsed < MovementSkillPinnedAfterTicks) continue;
            var moved = BodyContacts.Flat(pushed.Body.GlobalPosition - pushed.From).Length();
            if (moved >= MovementSkillPinnedShare * pushed.Distance * elapsed / pushed.Ticks) continue;
            if (!BlockedByStaticWorld(pushed)) continue;
            _pushedByMovementSkill.RemoveAt(i);
            _unmovedByMovementSkill.Add(Entities.Of(pushed.Body));
            if (!Overlaps(pushed.Body))
            {
                DropCollisionException(pushed.Body);
                continue;
            }
            _separatingFromMovementSkill.Add(pushed.Body);
            _motor.HaltSkillMoves();
        }
    }

    // Ticks from a run blast's claim until its hit has resolved and any push has moved the body.
    private const long RunBlastResolveTicks = 2;

    /// <summary>
    /// Whether this tick's <c>MoveAndSlide</c> in the run met something the blasts won't clear: a wall of static world geometry,
    /// or a body a run blast sent a claim for (<see cref="RunBlastResolveTicks"/> or more ticks ago) and hasn't moved since (a
    /// downed or spawning enemy, an ally). A body no blast has reached yet doesn't count: the next blast pushes it.
    /// </summary>
    private bool RunBlocked()
    {
        if (!_motor.IsRunning)
        {
            _runBlastReached.Clear();
            _runBlastMoved.Clear();
            return false;
        }
        var now = WorldClock.Tick;
        var minWall = Mathf.Cos(FloorMaxAngle);
        for (var i = 0; i < GetSlideCollisionCount(); i++)
        {
            // Freed here, not by the GC (see BodyContacts.Probe).
            using var hit = GetSlideCollision(i);
            if (hit.GetCollider() is not CollisionObject3D other || hit.GetNormal().Dot(UpDirection) >= minWall) continue;
            if (other is not CharacterBody3D)
            {
                if ((other.CollisionLayer & StaticWorldLayers) != 0) return true;
                continue;
            }
            var id = Entities.Peek(other);
            if (_runBlastReached.TryGetValue(id, out var reached) && reached <= now - RunBlastResolveTicks
                &&!(_runBlastMoved.TryGetValue(id, out var moved) && moved >= reached)) return true;
        }
        return false;
    }

    /// <summary>Whether a short move of the pushed body along its push runs into static world geometry (not another body).</summary>
    private static bool BlockedByStaticWorld(PushedBody pushed)
    {
        if (pushed.Body is not CharacterBody3D body || pushed.Direction.LengthSquared() < 1e-6f) return false;
        var probe = pushed.Direction.Normalized() * Mathf.Max(0.1f, pushed.Distance / pushed.Ticks);
        // Freed here, not by the GC (see BodyContacts.Probe).
        using var hit = new KinematicCollision3D();
        if (!body.TestMove(body.GlobalTransform, probe, hit, body.SafeMargin, false, 4)) return false;
        var minWall = Mathf.Cos(body.FloorMaxAngle);
        for (var i = 0; i < hit.GetCollisionCount(); i++)
            if (hit.GetCollider(i) is CollisionObject3D and not CharacterBody3D and var other && (other.CollisionLayer & StaticWorldLayers) != 0
                && hit.GetNormal(i).Dot(body.UpDirection) < minWall) return true;
        return false;
    }

    private void DropSeparatedExceptions()
    {
        for (var i = _separatingFromMovementSkill.Count - 1; i >= 0; i--)
        {
            var body = _separatingFromMovementSkill[i];
            if (!IsGone(body) && Overlaps(body)) continue;
            _separatingFromMovementSkill.RemoveAt(i);
            DropCollisionException(body);
        }
    }

    /// <summary>The velocity without its part toward a body the player still overlaps, so it can only move out of it, never through.</summary>
    private Vector3 NotDeeperIntoSeparating(Vector3 velocity)
    {
        foreach (var body in _separatingFromMovementSkill)
        {
            if (IsGone(body)) continue;
            var toward = BodyContacts.Flat(body.GlobalPosition - GlobalPosition);
            if (toward.LengthSquared() < 1e-8f) continue;
            toward = toward.Normalized();
            var along = velocity.Dot(toward);
            if (along > 0f) velocity -= toward * along;
        }
        return velocity;
    }

    private void DropCollisionException(PhysicsBody3D body)
    {
        if (!IsInstanceValid(body)) return;
        RemoveCollisionExceptionWith(body);
        body.RemoveCollisionExceptionWith(this);
    }

    /// <summary>Freed, out of the tree, dead, or off every collision layer: a corpse pins nothing and blocks nothing.</summary>
    private static bool IsGone(PhysicsBody3D body) =>
        !IsInstanceValid(body) || !body.IsInsideTree() || body.CollisionLayer == 0 || body is Enemy { IsDead: true } || DriveOf(body) is { State: TargetState.Dead };

    private bool Overlaps(PhysicsBody3D body) =>
        !IsGone(body) && BodyContacts.Flat(body.GlobalPosition - GlobalPosition).Length() < OwnFlatRadius + BodyContacts.FlatRadius(body);

    // The player's own collision shapes don't change at runtime, so their radius is read once.
    private float OwnFlatRadius => _ownFlatRadius ??= BodyContacts.FlatRadius(this);
    private float? _ownFlatRadius;

    private static TargetStateMachine? DriveOf(GodotObject body) => body switch
    {
        Enemy enemy => enemy.State,
        TrainingDummy dummy => dummy.State,
        _ => null,
    };

    private bool IsMovementSkillHit(HitEvent hit)
    {
        if (_motor.Chain.Skill is not { Data.Role: SkillRole.Movement } skill) return false;
        foreach (var own in skill.Hits)
            if (hit.AttackId == own.AttackId) return true;
        return hit.AttackId == skill.RunBlast?.AttackId;
    }

    /// <summary>
    /// Whether this hit moved its target and started its knockback (the target applies the hit before this event), not an
    /// older slide still running on a target that absorbed it.
    /// </summary>
    private static bool PushedBy(HitEvent hit) => Entities.Find(hit.TargetId) switch
    {
        Enemy enemy => enemy.State.LastHitPushed,
        TrainingDummy dummy => dummy.State.LastHitPushed,
        _ => false,
    };

    /// <summary>Freezes the player's gameplay clock for a landed hit's hit-stop (dealt or taken; overlaps take the max).</summary>
    private void StartHitStop(HitEvent hit)
    {
        if (!hit.Outcome.Lands() || hit.Reaction.HitStopTicks <= 0 || _input is null) return;
        _input.Clock.HitStop.Start(hit.Tick, hit.Reaction.HitStopTicks);
    }

    /// <summary>Whether the gameplay clock is frozen by hit-stop on the current physics tick.</summary>
    public bool InHitStop => _input is { } input && input.Clock.HitStop.Holds(WorldClock.Tick);

    /// <summary>
    /// A resolved hit on the player. A landed one freezes the clock for its hit-stop under the freeze budget, then
    /// flinches or floors the player and pushes them along the event's <see cref="HitEvent.Push"/> (the motor decides).
    /// </summary>
    public void ApplyHit(HitEvent hit)
    {
        // Read before the hit's reaction can cut the ultimate short: hits taken while it runs fill nothing.
        var duringOwnUltimate = _motor.Chain.Skill?.Data.Role == SkillRole.Ultimate;
        var hpLost = 0;
        var killed = false;
        if (hit.Outcome.Lands())
        {
            HitsTaken++;
            DamageTaken += hit.Damage;
            // On super armor the hit has no effect beyond its reduced damage: no received freeze and no reaction.
            LastReceivedFreezeTicks = !hit.SuperArmored && hit.Reaction.HitStopTicks > 0 && _input is not null
                ? _input.Clock.HitStop.StartReceived(hit.Tick, hit.Reaction.HitStopTicks)
                : 0;
            var reaction = hit.SuperArmored ? MotorEvents.None : _motor.TakeHit(hit.Outcome, hit.Push, hit.Reaction, 1f / GameTime.BaseTicksPerSecond);
            if ((reaction & (MotorEvents.Flinched | MotorEvents.KnockedDown)) != 0)
            {
                if ((reaction & MotorEvents.Flinched) != 0) Flinches++;
                else Knockdowns++;
                LastReactionTick = hit.Tick;
                // The cancelled swing stops hitting at once, and an earlier guard press can't make the next guard perfect.
                CancelHitboxes();
                FreshGuardPressTick = -1;
                UpdateVisual();
            }
            if (hit.DamageCarry is { } carry) Life.KeepDamageCarry(carry);
            var life = Life.TakeDamage(hit.Damage, hit.Tick, RunState.Current);
            if ((life & LifeEvents.DamageTaken) != 0)
            {
                hpLost = Life.LastDamageTaken;
                TookDamage?.Invoke(Life.LastDamageTaken);
            }
            killed = (life & LifeEvents.Died) != 0;
            // Before OnDied, which empties the gauge for every death.
            _skillProgress?.Wrath.OnHitTaken(hit.Outcome, hpLost, killed, duringOwnUltimate, Passives, ItemTotals.Stats, LootSession.Current.Catalog.Tuning);
            if (killed) OnDied((life & LifeEvents.Out) != 0);
        }
        else
        {
            HitsAvoided++;
            // One roll per enemy hit a perfect guard catches (the authority's seeded RNG).
            _skillProgress?.Wrath.OnHitTaken(hit.Outcome, 0, killed: false, duringOwnUltimate, Passives, ItemTotals.Stats, LootSession.Current.Catalog.Tuning);
        }
        if (hit.Outcome is HitOutcome.Blocked or HitOutcome.PerfectGuard) HitsGuarded++;
        if (hit.Outcome == HitOutcome.PerfectGuard) PerfectGuards++;
        // A perfect guard isn't pushed back: the player stays in reach to punish the staggered attacker.
        if (hit.Outcome == HitOutcome.Blocked) _motor.Pushback(hit.Away);
        LastHitTick = hit.Tick;
        LastHitOutcome = hit.Outcome;
        HitReceived?.Invoke(hit.Outcome, hit.Damage);
    }

    /// <summary>
    /// HP reached 0 on this tick: the player falls and can't act (the motor's dead state), the swing in progress stops,
    /// and every buffered press is dropped. Then "died" and, with no revive left, "out".
    /// </summary>
    private void OnDied(bool outOfRevives)
    {
        _motor.Die();
        Deaths++;
        // Death empties the Wrath gauge and ends a running buff.
        _skillProgress?.Wrath.OnDeath();
        SyncWrath();
        CancelHitboxes();
        FreshGuardPressTick = -1;
        _input?.ClearBuffer();
        UpdateVisual();
        Died?.Invoke();
        if (outOfRevives) WentOut?.Invoke();
    }

    /// <summary>
    /// Revives a dead player where they lie, with full HP and the revive's invulnerable window, and drops every buffered
    /// press again. Returns false (nothing changes) unless dead with a revive offered.
    /// </summary>
    public bool Revive()
    {
        if (!Life.CanRevive) return false;
        Life.Revive(WorldClock.Tick, RunState.Current);
        _motor.Revive();
        if (_skillProgress?.User.Mp is { Tuning.RefillOnRevive: true } mp) mp.Refill();
        Revives++;
        FreshGuardPressTick = -1;
        _input?.ClearBuffer();
        UpdateVisual();
        Revived?.Invoke();
        return true;
    }

    /// <summary>Replaces the life data of a living player, who starts again at full HP (scenarios). Ignored while dead or out.</summary>
    public void UseLifeTuning(PlayerLifeTuning tuning)
    {
        if (!Life.IsLiving) return;
        UseLife(tuning);
    }

    private void UseLife(PlayerLifeTuning tuning)
    {
        var name = Name;
        Life = new PlayerLife(EntityId, tuning) { Warn = message => GD.PushWarning($"[player] {name}: {message}") };
        foreach (var p in Life.Problems) GD.PushWarning($"[player] {Name}: life {p}");
        // A new life starts full, the level's and the learned passives' max HP included.
        ApplyLevelGains();
        Life.SetPassiveMaxHp(Passives.MaxHp);
    }

    /// <summary>
    /// Brings max HP and MP in line with the level in this player's session record (<see cref="PlayerSkills.Level"/>); HP and
    /// MP move by the same amount as their max. Runs every tick, so a level from anywhere (kills, a run's EXP, the console) applies.
    /// </summary>
    public void ApplyLevelGains()
    {
        if (_skillProgress is not { } progress) return;
        if (Life.MaxHpBonus != progress.Level.MaxHpBonus) Life.SetMaxHpBonus(progress.Level.MaxHpBonus);
        progress.User.Mp.SetMaxBonus(progress.Level.MaxMpBonus);
    }

    /// <summary>
    /// The "entered boss room" hook: refills a living player's HP when the life data says so, and their MP when the MP
    /// data says so. Returns whether HP was refilled.
    /// </summary>
    public bool EnterBossRoom()
    {
        if (Life.IsLiving && _skillProgress?.User.Mp is { Tuning.RefillOnBossRoom: true } mp) mp.Refill();
        return Life.RefillForBossRoom();
    }

    /// <summary>Moves the player to <paramref name="position"/> at rest, facing <paramref name="yaw"/> (radians). A dead player stays dead.</summary>
    public void Teleport(Vector3 position, float yaw = 0f)
    {
        _motor.Reset(yaw);
        if (!Life.IsLiving) _motor.Die();
        FreshGuardPressTick = -1;
        _pendingGuardPressTick = -1;
        _input?.Clock.HitStop.Clear();
        CancelHitboxes();
        Velocity = Vector3.Zero;
        GlobalPosition = position;
        Rotation = new Vector3(0, _motor.Yaw, 0);
        UpdateVisual();
        ResetPhysicsInterpolation();
        Teleported?.Invoke();
    }

    /// <summary>Drops every buffered press (a server's forced state takes back the actions they would start).</summary>
    public void DropBufferedPresses() => _input?.ClearBuffer();

    private long _dodgesHeldUntil = long.MinValue;
    private long _actionsHeldUntil = long.MinValue;

    /// <summary>
    /// For the next <paramref name="dodgeTicks"/> world ticks no dodge starts, and for the next <paramref name="actionTicks"/> no attack
    /// or skill: their presses are dropped and the attack and skill holds ignored (a server's forced state carries the spacing of the
    /// starts before it, and refuses a start inside it).
    /// </summary>
    public void HoldStarts(int dodgeTicks, int actionTicks)
    {
        _dodgesHeldUntil = WorldClock.Tick + Math.Max(dodgeTicks, 0);
        _actionsHeldUntil = WorldClock.Tick + Math.Max(actionTicks, 0);
    }

    /// <summary>Dev console teleport: keeps the current facing.</summary>
    public void TeleportTo(Vector3 position) => Teleport(position, _motor.Yaw);

    /// <summary>
    /// Placeholder cue: the body blinks see-through while the revive invulnerability runs (PROVENANCE.md). Mesh transparency,
    /// not <c>Visible</c>: the camera owns the body's visibility (it hides it when the arm is short).
    /// </summary>
    private void UpdateReviveCue()
    {
        ReviveCueRunning = Life.IsInvulnerable;
        var blink = Math.Max(1, ReviveBlinkFrames);
        var faded = ReviveCueRunning && WorldClock.Tick / blink % 2 == 1;
        if (faded == BodyFaded) return;
        BodyFaded = faded;
        foreach (var mesh in _bodyMeshes)
            if (IsInstanceValid(mesh)) mesh.Transparency = faded ? ReviveBlinkTransparency : 0f;
    }

    private void CollectMeshes(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is GeometryInstance3D mesh) _bodyMeshes.Add(mesh);
            CollectMeshes(child);
        }
    }

    private readonly List<GeometryInstance3D> _bodyMeshes = [];

    private MeshInstance3D? _superArmorCue;

    /// <summary>The placeholder super armor cue (a gold ring around the body) is showing: a running skill's super armor window is open.</summary>
    public bool SuperArmorCueShown => _superArmorCue?.Visible == true;

    private void AddSuperArmorCue()
    {
        if (_superArmorCue is not null) return;
        _superArmorCue = new MeshInstance3D
        {
            Name = "SuperArmorCue",
            Mesh = new TorusMesh { InnerRadius = 0.55f, OuterRadius = 0.68f },
            Position = new Vector3(0, 1f, 0),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false,
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = new Color(1f, 0.78f, 0.25f, 0.7f),
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            },
        };
        AddChild(_superArmorCue);
    }

    /// <summary>True while the chosen advanced branch carries the shield on the back (its data's <see cref="SkillBranchInfo.ShieldOnBack"/>).</summary>
    public bool ShieldOnBack { get; private set; }

    /// <summary>The shield's resting place follows the chosen branch: in hand, or on the back (greybox; real models wait).</summary>
    private void SyncShieldPlace()
    {
        var tree = _skillProgress?.Tree;
        var onBack = tree?.Branch is { } branch && tree.Data.BranchInfo(branch).ShieldOnBack;
        if (onBack == ShieldOnBack || _shieldSocket is null) return;
        ShieldOnBack = onBack;
        var rest = onBack ? HolsterPose.ShieldStowed : _shieldInHand;
        _swing?.SetShieldRest(rest);
        _guardPose?.SetShieldRest(rest);
        _holsterPose?.SetShieldRest(rest);
        // The swing and guard poses run after this and win on this tick when they hold the shield.
        _holsterPose?.Reapply();
    }

    private MeshInstance3D? _runBlastCue;
    private long _runBlastCueUntilTick = long.MinValue;

    /// <summary>Ticks the placeholder run blast cue (a flat translucent slab over the blast's box) shows after each blast.</summary>
    [Export(PropertyHint.Range, "0,60,1,suffix:ticks")] public int RunBlastCueTicks { get; set; } = 3;

    /// <summary>The placeholder run blast cue is showing: a run blast went off within the last <see cref="RunBlastCueTicks"/> ticks.</summary>
    public bool RunBlastCueShown => _runBlastCue?.Visible == true;

    private void ShowRunBlastCue(SkillHit blast)
    {
        if (RunBlastCueTicks <= 0) return;
        var size = ToGodot(blast.HitboxSize);
        var centre = ToGodot(blast.HitboxOffset);
        _runBlastCue ??= new MeshInstance3D
        {
            Name = "RunBlastCue",
            Mesh = new BoxMesh(),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = new Color(0.95f, 0.9f, 0.7f, 0.35f),
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            },
        };
        if (_runBlastCue.GetParent() is null) AddChild(_runBlastCue);
        ((BoxMesh)_runBlastCue.Mesh).Size = new Vector3(Mathf.Abs(size.X), 0.04f, Mathf.Abs(size.Z));
        _runBlastCue.Position = new Vector3(centre.X, 0.05f, centre.Z);
        _runBlastCue.Visible = true;
        _runBlastCueUntilTick = _lastStepTick + RunBlastCueTicks;
    }

    /// <summary>Ticks the placeholder ultimate flash (a bright sphere around the body) shows from the ultimate's first active tick.</summary>
    [Export(PropertyHint.Range, "0,60,1,suffix:ticks")] public int UltimateFlashTicks { get; set; } = 8;

    private MeshInstance3D? _ultimateFlash;
    private long _ultimateFlashUntilTick = long.MinValue;
    private MeshInstance3D? _buffAura;

    /// <summary>The placeholder ultimate flash is showing.</summary>
    public bool UltimateFlashShown => _ultimateFlash?.Visible == true;

    /// <summary>The placeholder buff aura (a coloured column around the body) is showing: an ultimate's buff runs.</summary>
    public bool BuffAuraShown => _buffAura?.Visible == true;

    private static MeshInstance3D CueMesh(string name, Mesh mesh, Color colour) => new()
    {
        Name = name,
        Mesh = mesh,
        CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        Visible = false,
        MaterialOverride = new StandardMaterial3D
        {
            AlbedoColor = colour,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        },
    };

    /// <summary>The flash's radius in metres: the ultimate's farthest hitbox corner on the ground plane, 2.2 m without hits.</summary>
    public float UltimateFlashRadius { get; private set; }

    private static float FlashReach(ResolvedSkill? skill)
    {
        if (skill is null || skill.Hits.Count == 0) return 2.2f;
        return skill.Hits.Max(h =>
        {
            var o = h.Hit.HitboxOffset;
            var s = h.Hit.HitboxSize;
            return MathF.Sqrt(o.X * o.X + o.Z * o.Z) + MathF.Sqrt(s.X * s.X + s.Z * s.Z) / 2f;
        });
    }

    private void ShowUltimateFlash(ResolvedSkill? skill)
    {
        if (UltimateFlashTicks <= 0) return;
        if (_ultimateFlash is null)
        {
            _ultimateFlash = CueMesh("UltimateFlash", new SphereMesh { Radius = 1f, Height = 2f }, new Color(1f, 0.95f, 0.8f, 0.45f));
            _ultimateFlash.Position = new Vector3(0, 1f, 0);
            AddChild(_ultimateFlash);
        }
        UltimateFlashRadius = FlashReach(skill);
        _ultimateFlash.Scale = Vector3.One * UltimateFlashRadius;
        _ultimateFlash.Visible = true;
        _ultimateFlashUntilTick = _lastStepTick + UltimateFlashTicks;
    }

    /// <summary>The aura's colour per buff kind: red for damage, steel blue for resistance (placeholder).</summary>
    private static Color AuraColour(UltimateBuff buff) =>
        buff.DamagePercent >= buff.DamageResistancePercent ? new Color(0.95f, 0.25f, 0.15f, 0.3f) : new Color(0.35f, 0.6f, 0.95f, 0.3f);

    private void UpdateWrathCues()
    {
        if (_ultimateFlash is not null) _ultimateFlash.Visible = _lastStepTick < _ultimateFlashUntilTick;
        var buff = _skillProgress?.Wrath.Buff;
        if (buff is null)
        {
            if (_buffAura is not null) _buffAura.Visible = false;
            return;
        }
        if (_buffAura is null)
        {
            _buffAura = CueMesh("BuffAura", new CylinderMesh { TopRadius = 0.75f, BottomRadius = 0.75f, Height = 2.1f }, AuraColour(buff));
            _buffAura.Position = new Vector3(0, 1.05f, 0);
            AddChild(_buffAura);
        }
        ((StandardMaterial3D)_buffAura.MaterialOverride).AlbedoColor = AuraColour(buff);
        _buffAura.Visible = true;
    }

    private void UpdateVisual()
    {
        SyncShieldPlace();
        UpdateWrathCues();
        if (_runBlastCue is not null) _runBlastCue.Visible = _lastStepTick < _runBlastCueUntilTick;
        // Stow first: on the tick an attack press draws, the swing's pose must win.
        // On the tick an attack ends the swing puts the sockets to rest, so the stowed pose is written again after it.
        _holsterPose?.Apply(_motor.Holstered);
        if (_swing?.Apply(_motor.Chain, _motor.SkillSide) == true) _holsterPose?.Reapply();
        // A skill's guard shows the raised shield, except while its swing strikes with the shield.
        _guardPose?.Apply(_motor.IsGuarding || (_motor.InSkillGuard && _swing?.ShieldStriking != true), _swing?.Posing == true);
        if (_superArmorCue is not null) _superArmorCue.Visible = _motor.HasSuperArmor;
        if (_visual is null) return;
        var t = _motor.Tuning.LandingTicks > 0 ? (float)_motor.LandingTicksLeft / _motor.Tuning.LandingTicks : 0f;
        var squash = LandingSquash * t;
        _visual.Scale = new Vector3(1 + squash * 0.5f, 1 - squash, 1 + squash * 0.5f);
        _visual.Rotation = new Vector3(Mathf.DegToRad(ReactionTilt()), 0, 0);
    }

    /// <summary>Placeholder pose, tipping back (+X turns the top toward +Z, the back): a small lean while flinching, lying while floored or dead, rising while getting up.</summary>
    private float ReactionTilt()
    {
        var r = _motor.Reactions;
        return _motor.State switch
        {
            MotorState.Flinching => FlinchLeanDegrees,
            MotorState.KnockedDown => KnockdownTiltDegrees,
            MotorState.Dead => DeadTiltDegrees,
            MotorState.GettingUp when r.GetUpTicks > 0 => KnockdownTiltDegrees * (1f - (float)_motor.ReactionTick / r.GetUpTicks),
            _ => 0f,
        };
    }

    private MovementTuning ReadTuning() => new()
    {
        RunSpeed = RunSpeed,
        SprintSpeed = SprintSpeed,
        GroundAcceleration = GroundAcceleration,
        GroundDeceleration = GroundDeceleration,
        AirAcceleration = AirAcceleration,
        AirDeceleration = AirDeceleration,
        TurnSpeedDegrees = TurnSpeedDegrees,
        JumpHeight = JumpHeight,
        Gravity = Gravity,
        FallGravityMultiplier = FallGravityMultiplier,
        JumpReleaseGravityMultiplier = JumpReleaseGravityMultiplier,
        MaxFallSpeed = MaxFallSpeed,
        CoyoteTicks = CoyoteTicks,
        JumpBufferTicks = JumpBufferTicks,
        LandingTicks = LandingTicks,
        LandingMinFallSpeed = LandingMinFallSpeed,
        LandingSpeedFactor = LandingSpeedFactor,
    };

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    /// <summary>Hurtbox radius used when the hurtbox shape can't be read (the shipped capsule's).</summary>
    public const float DefaultHurtboxRadius = 0.35f;

    /// <summary>This player's dodge, movement and attack data, sanitized, from its exports only (the dungeon server judges reports by it).</summary>
    public (DodgeTuning Dodge, MovementTuning Movement, AttackChainTuning Attacks) ReportData() =>
        ((DodgeFrames?.ToTuning() ?? new DodgeTuning()).Sanitized(out _), ReadTuning().Sanitized(out _), (Attacks?.ToTuning([]) ?? new AttackChainTuning()).Sanitized(out _));

    /// <summary>
    /// The boss avoidability check's player numbers from this player's data (dodge, run, reactions, attack and skill
    /// hit-stops, hurtbox radius) and a boss body of <paramref name="bossBodyRadius"/>. Reads only exports and resources
    /// (the skills from <see cref="SkillCatalog"/>), so it works before the player is ready.
    /// </summary>
    public Ashgate.Combat.Bosses.BossAvoidabilityRules AvoidabilityRules(float bossBodyRadius)
    {
        var dodge = (DodgeFrames?.ToTuning() ?? new DodgeTuning()).Sanitized(out _);
        var reactions = (Reactions?.ToTuning() ?? new ReactionTuning()).Sanitized(out _);
        var attacks = Attacks?.ToTuning([]) ?? new AttackChainTuning();
        var radius = GetNodeOrNull<CollisionShape3D>("Hurtbox/Shape")?.Shape switch
        {
            CapsuleShape3D capsule => capsule.Radius,
            CylinderShape3D cylinder => cylinder.Radius,
            _ => DefaultHurtboxRadius,
        };
        return Ashgate.Combat.Bosses.BossAvoidabilityRules.FromPlayer(dodge, ReadTuning().Sanitized(out _), reactions, attacks, radius, bossBodyRadius,
            skills: SkillCatalog.Current.SkillsOf(SkillSession.DefaultClass));
    }
}
