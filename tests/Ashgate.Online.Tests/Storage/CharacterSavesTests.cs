using Ashgate.BackendClient;
using Ashgate.Combat.Skills;
using Ashgate.Online.Storage;

namespace Ashgate.Online.Tests.Storage;

/// <summary>The save queue over the in-memory store: one write in flight, resends, settling and stopping.</summary>
public class CharacterSavesTests
{
    private static IReadOnlyList<StoreCall> Calls(SaveWorld w, Guid id) => [.. w.Memory.Log.Where(e => e.Id == id).Select(e => e.Call)];

    [Fact]
    public void A_clean_load_writes_nothing()
    {
        var w = new SaveWorld();
        var id = w.Seed();
        w.Load(id);

        w.Run(10);

        Assert.Empty(w.Writes(id));
        Assert.True(w.Saves.IsSettled(id));
    }

    [Fact]
    public void A_load_that_fixes_something_writes_it_once()
    {
        var w = new SaveWorld();
        var id = w.Seed(generator: false);
        w.Load(id);

        w.Run(10);

        var write = Assert.Single(w.Writes(id));
        Assert.Equal(StoreCall.SetItems, write.Call);
        Assert.True(write.Stored);
        Assert.NotNull(w.Memory.Stored(id)!.Value.Items.EnhancementRng);
        w.Saves.Save(id);
        w.Run(10);
        Assert.Single(w.Writes(id));
    }

    [Fact]
    public void Changes_made_while_a_write_is_out_wait_and_go_together_in_the_next_write()
    {
        var w = new SaveWorld();
        var id = w.Seed(xp: 0);
        var record = w.Load(id);
        w.Memory.HoldWrites();

        record.Progress.AddExp(5);
        w.Saves.Save(id);
        w.Run();
        Assert.Equal(1, w.Memory.HeldCount);
        record.Progress.AddExp(7);
        w.Saves.Save(id);
        record.Progress.AddExp(11);
        w.Saves.Save(id);
        w.Run(5);
        Assert.Equal(1, w.Memory.HeldCount);

        w.Memory.ReleaseHeld();
        w.UpdateUntil(() => w.Saves.IsSettled(id));

        var writes = w.Writes(id).ToList();
        Assert.Equal(2, writes.Count);
        Assert.All(writes, e => Assert.True(e.Stored));
        Assert.Equal(7u, writes[0].SentVersion);
        Assert.Equal(8u, writes[1].SentVersion);
        Assert.Equal(record.Progress.Exp, w.Memory.Stored(id)!.Value.Character.Xp);
        Assert.Equal(1, w.Memory.MaxWritesInFlight(id));
    }

    [Fact]
    public void Progress_skill_and_item_writes_of_one_character_never_overlap()
    {
        var w = new SaveWorld();
        var id = w.Seed();
        var record = w.Load(id);
        record.Progress.AddExp(3);
        Assert.Equal(SkillbarResult.Done, record.Skillbar.Assign(2, "warrior.rise"));
        w.GiveOre(record);
        w.Memory.HoldWrites();
        w.Saves.Save(id);

        for (var i = 0; i < 3; i++)
        {
            w.UpdateUntil(() => w.Memory.HeldCount == 1);
            w.Run(3);
            Assert.Equal(1, w.Memory.HeldCount);
            if (i < 2)
            {
                w.Memory.ReleaseHeld();
                w.Memory.HoldWrites();
            }
            else w.Memory.ReleaseHeld();
        }
        w.UpdateUntil(() => w.Saves.IsSettled(id));

        Assert.Equal([StoreCall.SetProgress, StoreCall.SetSkills, StoreCall.SetItems], w.Writes(id).Select(e => e.Call));
        Assert.Equal([7u, 8u, 9u], w.Writes(id).Select(e => e.SentVersion!.Value));
        Assert.Equal(1, w.Memory.MaxWritesInFlight(id));
    }

    [Fact]
    public void A_resend_after_a_lost_answer_lands_once_and_the_next_write_carries_only_new_changes()
    {
        var w = new SaveWorld();
        var id = w.Seed(xp: 0);
        var record = w.Load(id);
        w.Memory.Inject(id, StoreCall.SetProgress, StoreInjection.LoseAnswer());
        record.Progress.AddExp(5);
        w.Saves.Save(id);

        w.Run(w.Saves.Tuning.FirstResendDelayTicks + 1);

        Assert.True(w.Saves.IsSettled(id));
        var writes = w.Writes(id).ToList();
        Assert.Equal(2, writes.Count);
        Assert.True(writes[0].Stored);
        Assert.Equal(BackendFailure.Conflict, writes[1].Outcome);
        Assert.Equal(writes[0].SentVersion, writes[1].SentVersion);
        Assert.Equal(5, w.Memory.Stored(id)!.Value.Character.Xp);
        Assert.Empty(w.Alerts);

        record.Progress.AddExp(1);
        w.Saves.Save(id);
        w.Run(2);
        Assert.Equal(6, w.Memory.Stored(id)!.Value.Character.Xp);
        Assert.Equal(1, w.Writes(id).Count(e => e.Stored && e.SentVersion == 8));
    }

    [Fact]
    public void A_write_that_never_reached_the_store_is_resent_and_lands()
    {
        var w = new SaveWorld();
        var id = w.Seed(xp: 0);
        var record = w.Load(id);
        w.Memory.Inject(id, StoreCall.SetProgress, StoreInjection.Fail(BackendFailure.Unreachable));
        w.Memory.Inject(id, StoreCall.SetProgress, StoreInjection.Fail(BackendFailure.UnexpectedStatus, 503));
        record.Progress.AddExp(5);
        w.Saves.Save(id);

        w.Run(1000);

        Assert.Equal([false, false, true], w.Writes(id).Select(e => e.Stored));
        Assert.Equal(5, w.Memory.Stored(id)!.Value.Character.Xp);
        Assert.Empty(w.Alerts);
    }

    [Fact]
    public void An_answer_lost_after_a_success_status_is_settled_by_a_read_without_a_resend()
    {
        var w = new SaveWorld();
        var id = w.Seed(xp: 0);
        var record = w.Load(id);
        w.Memory.Inject(id, StoreCall.SetProgress, StoreInjection.LoseAnswer(200));
        record.Progress.AddExp(5);
        w.Saves.Save(id);

        w.Run(1000);

        Assert.Single(w.Writes(id));
        Assert.Contains(StoreCall.GetCharacter, Calls(w, id).Skip(4));
        Assert.True(w.Saves.IsSettled(id));
        record.Progress.AddExp(1);
        w.Saves.Save(id);
        w.Run();
        Assert.True(w.Writes(id).Last().Stored);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_cancelled_write_is_resent_until_its_outcome_is_clear(bool storedFirst)
    {
        var w = new SaveWorld();
        var id = w.Seed(xp: 0);
        var record = w.Load(id);
        w.Memory.Inject(id, StoreCall.SetProgress, StoreInjection.Cancel(storedFirst));
        record.Progress.AddExp(5);
        w.Saves.Save(id);

        w.Run(1000);

        Assert.True(w.Saves.IsSettled(id));
        Assert.Equal(1, w.Writes(id).Count(e => e.Stored));
        Assert.Equal(5, w.Memory.Stored(id)!.Value.Character.Xp);
        Assert.Empty(w.Alerts);
    }

    [Fact]
    public void Resends_wait_longer_each_time_up_to_the_cap_and_alert_once_after_the_set_tries()
    {
        var w = new SaveWorld(tuning: new SaveTuning { FirstResendDelayTicks = 60, MaxResendDelayTicks = 200, AlertAfterTries = 3 });
        var id = w.Seed(xp: 0);
        var record = w.Load(id);
        for (var i = 0; i < 5; i++) w.Memory.Inject(id, StoreCall.SetProgress, StoreInjection.Fail(BackendFailure.Unreachable));
        record.Progress.AddExp(5);
        w.Saves.Save(id);

        var sentAt = new List<long>();
        for (var i = 0; i < 2000 && !w.Saves.IsSettled(id); i++)
        {
            var before = w.Writes(id).Count();
            w.Run();
            if (w.Writes(id).Count() > before) sentAt.Add(w.Tick);
        }

        Assert.Equal([60L, 120, 200, 200, 200], sentAt.Zip(sentAt.Skip(1), (a, b) => b - a));
        var alert = Assert.Single(w.Alerts);
        Assert.Equal(SaveAlertKind.StillUnsettled, alert.Kind);
        Assert.Equal(5, w.Memory.Stored(id)!.Value.Character.Xp);
    }

    [Fact]
    public void An_answer_lost_after_a_success_status_counts_toward_the_still_unsettled_alert()
    {
        var w = new SaveWorld(tuning: new SaveTuning { AlertAfterTries = 1 });
        var id = w.Seed(xp: 0);
        var record = w.Load(id);
        w.Memory.Inject(id, StoreCall.SetProgress, StoreInjection.LoseAnswer(200));
        w.Memory.Inject(id, StoreCall.GetCharacter, StoreInjection.Fail(BackendFailure.Unreachable));
        record.Progress.AddExp(5);
        w.Saves.Save(id);

        w.Run(1000);

        Assert.True(w.Saves.IsSettled(id));
        Assert.Equal(SaveAlertKind.StillUnsettled, Assert.Single(w.Alerts).Kind);
        Assert.Equal(5, w.Memory.Stored(id)!.Value.Character.Xp);
    }

    [Theory]
    [InlineData(BackendFailure.Unauthorized, 401)]
    [InlineData(BackendFailure.Forbidden, 403)]
    public void A_refused_server_key_is_resent_with_the_growing_delay_and_alerts_the_process_once(BackendFailure failure, int status)
    {
        var w = new SaveWorld(tuning: new SaveTuning { AlertAfterTries = 2 });
        var a = w.Seed(xp: 0);
        var b = w.Seed(xp: 0, itemId: 11);
        var ra = w.Load(a, 1);
        var rb = w.Load(b, 2);
        for (var i = 0; i < 2; i++) w.Memory.Inject(a, StoreCall.SetProgress, StoreInjection.Fail(failure, status));
        w.Memory.Inject(b, StoreCall.SetProgress, StoreInjection.Fail(failure, status));
        ra.Progress.AddExp(5);
        rb.Progress.AddExp(3);
        w.Saves.Save(a);
        w.Saves.Save(b);

        var sentAt = new List<long>();
        for (var i = 0; i < 2000 && !w.Saves.IsSettled(a); i++)
        {
            var before = w.Writes(a).Count();
            w.Run();
            if (w.Writes(a).Count() > before) sentAt.Add(w.Tick);
        }
        w.Run(1000);

        Assert.Equal([60L, 120], sentAt.Zip(sentAt.Skip(1), (x, y) => y - x));
        Assert.Null(w.Saves.StopReason(a));
        Assert.Null(w.Saves.StopReason(b));
        Assert.Equal(5, w.Memory.Stored(a)!.Value.Character.Xp);
        Assert.Equal(3, w.Memory.Stored(b)!.Value.Character.Xp);
        var alert = Assert.Single(w.Alerts);
        Assert.Equal((a, SaveAlertKind.StillUnsettled), (alert.CharacterId, alert.Kind));
        Assert.Single(w.Lines, l => l.Contains("refused this server's key"));
    }

    [Fact]
    public void An_unexplained_conflict_stops_writing_with_an_alert_and_leaves_the_record_as_it_is()
    {
        var w = new SaveWorld();
        var id = w.Seed(xp: 0);
        var record = w.Load(id);
        w.Memory.ForeignWrite(id);
        record.Progress.AddExp(5);
        w.Saves.Save(id);

        w.Run(1000);

        Assert.Equal(BackendFailure.Conflict, Assert.Single(w.Writes(id)).Outcome);
        Assert.DoesNotContain(StoreCall.GetCharacter, Calls(w, id).Skip(3));
        Assert.Equal(SaveAlertKind.UnexplainedConflict, Assert.Single(w.Alerts).Kind);
        Assert.NotNull(w.Saves.StopReason(id));
        Assert.Equal(5, record.Progress.Exp);

        record.Progress.AddExp(1);
        Assert.False(w.Saves.Save(id));
        w.Run(1000);
        Assert.Single(w.Writes(id));
        Assert.Equal(6, record.Progress.Exp);
    }

    [Fact]
    public void A_fresh_read_holding_the_write_but_another_change_elsewhere_still_stops_writing()
    {
        var w = new SaveWorld();
        var id = w.Seed();
        var record = w.Load(id);
        w.Memory.Inject(id, StoreCall.SetItems, StoreInjection.LoseAnswer());
        w.GiveOre(record);
        w.Saves.Save(id);
        w.Run();
        // Another writer changes only the progress: the items read still holds what was sent.
        w.Memory.ForeignWrite(id);

        w.Run(1000);

        Assert.Equal(SaveAlertKind.UnexplainedConflict, Assert.Single(w.Alerts).Kind);
        Assert.Equal(2, w.Writes(id).Count());
    }

    [Fact]
    public void A_conflict_on_a_resend_whose_fresh_read_shows_another_writer_stops_writing()
    {
        var w = new SaveWorld();
        var id = w.Seed(xp: 0);
        var record = w.Load(id);
        w.Memory.Inject(id, StoreCall.SetProgress, StoreInjection.LoseAnswer());
        record.Progress.AddExp(5);
        w.Saves.Save(id);
        w.Run();
        w.Memory.ForeignWrite(id);

        w.Run(1000);

        Assert.Equal(2, w.Writes(id).Count());
        Assert.Equal(SaveAlertKind.UnexplainedConflict, Assert.Single(w.Alerts).Kind);
        Assert.Equal(5, record.Progress.Exp);
    }

    [Fact]
    public void Any_other_answer_to_a_resend_stops_writing()
    {
        var w = new SaveWorld();
        var id = w.Seed(xp: 0);
        var record = w.Load(id);
        w.Memory.Inject(id, StoreCall.SetProgress, StoreInjection.Fail(BackendFailure.Unreachable));
        w.Memory.Inject(id, StoreCall.SetProgress, StoreInjection.Fail(BackendFailure.Rejected, 422));
        record.Progress.AddExp(5);
        w.Saves.Save(id);

        w.Run(1000);

        Assert.Equal(2, w.Writes(id).Count());
        Assert.Equal(SaveAlertKind.Rejected, Assert.Single(w.Alerts).Kind);
        Assert.Contains("a resend", w.Alerts[0].Text);
    }

    [Theory]
    [InlineData(null, "too big, nothing sent")]
    [InlineData(400, "the backend refused a value")]
    [InlineData(413, "too large for the backend or a proxy")]
    public void A_refused_item_write_says_which_kind_of_refusal_it_was(int? status, string expected)
    {
        var w = new SaveWorld();
        var id = w.Seed();
        var record = w.Load(id);
        w.Memory.Inject(id, StoreCall.SetItems, StoreInjection.Fail(BackendFailure.Invalid, status));
        w.GiveOre(record);
        w.Saves.Save(id);

        w.Run(10);

        var alert = Assert.Single(w.Alerts);
        Assert.Equal(SaveAlertKind.Rejected, alert.Kind);
        Assert.Contains(expected, alert.Text);
        Assert.Contains("on every try", alert.Text);
    }

    [Fact]
    public void A_deleted_character_stops_writing_reports_the_removal_and_is_let_go()
    {
        var w = new SaveWorld();
        var id = w.Seed(xp: 0);
        var record = w.Load(id, playerId: 4);
        w.Memory.Delete(id);
        record.Progress.AddExp(5);
        w.Saves.Save(id);

        w.Run(1000);

        Assert.Equal(SaveAlertKind.NotFound, Assert.Single(w.Alerts).Kind);
        Assert.Equal(5, record.Progress.Exp);
        Assert.True(w.Saves.Release(id));
        w.Run();
        var release = Assert.Single(w.Releases);
        Assert.False(release.Saved);
        Assert.False(w.Saves.IsHeld(id));
        Assert.DoesNotContain(w.Session.Players, p => p.PlayerId == 4);
    }

    [Fact]
    public void A_level_down_below_ten_clears_the_branch_first_and_a_failed_level_write_is_retried()
    {
        var w = new SaveWorld();
        var id = w.Seed(level: 12, branch: AdvancedBranch.BranchA);
        var record = w.Load(id);
        record.Progress.SetLevel(9, 0);
        Assert.True(record.Tree.KeepBranchFor(9));
        w.Memory.Inject(id, StoreCall.SetProgress, StoreInjection.Fail(BackendFailure.Unreachable));
        w.Saves.Save(id);

        w.Run(1000);

        Assert.Equal([(StoreCall.SetSkills, true), (StoreCall.SetProgress, false), (StoreCall.SetProgress, true)],
            w.Writes(id).Select(e => (e.Call, e.Stored)));
        var stored = w.Memory.Stored(id)!.Value;
        Assert.Equal(9, stored.Character.Level);
        Assert.Null(stored.Skills.AdvancedClass);
        Assert.Empty(w.Alerts);
    }

    [Fact]
    public void Reaching_level_ten_and_choosing_a_branch_writes_the_level_before_the_branch()
    {
        var w = new SaveWorld();
        var id = w.Seed(level: 9);
        var record = w.Load(id);
        record.Progress.AddExp(record.Progress.ExpToNext);
        Assert.Equal(10, record.Progress.Level);
        Assert.Equal(SkillTreeResult.Done, record.Tree.ChooseBranch(SkillSection.BranchA, 10));
        w.Saves.Save(id);

        w.Run(10);

        Assert.Equal([(StoreCall.SetProgress, true), (StoreCall.SetSkills, true)], w.Writes(id).Select(e => (e.Call, e.Stored)));
        Assert.Equal(AdvancedBranch.BranchA, w.Memory.Stored(id)!.Value.Skills.AdvancedClass);
        Assert.Empty(w.Alerts);
    }

    [Fact]
    public void Versions_that_wrap_are_still_new_versions()
    {
        var w = new SaveWorld();
        var id = w.Seed(version: uint.MaxValue);
        var record = w.Load(id);
        w.Memory.Inject(id, StoreCall.SetProgress, StoreInjection.LoseAnswer());
        record.Progress.AddExp(5);
        w.Saves.Save(id);
        w.Run(1000);
        record.Progress.AddExp(1);
        w.Saves.Save(id);
        w.Run(10);

        Assert.Empty(w.Alerts);
        Assert.Equal([uint.MaxValue, uint.MaxValue, 0u], w.Writes(id).Select(e => e.SentVersion!.Value));
        Assert.Equal(6, w.Memory.Stored(id)!.Value.Character.Xp);
    }

    [Fact]
    public void A_character_already_held_or_a_player_id_already_used_is_refused_with_nothing_loaded()
    {
        var w = new SaveWorld();
        var id = w.Seed();
        var other = w.Seed(itemId: 11);
        w.Load(id, playerId: 1);
        var reads = w.ReadAll(id);

        Assert.False(w.Saves.TryLoad(reads, SaveWorld.Rules, w.Session, 2, out _, out var problem));
        Assert.Contains("already loaded", problem);
        Assert.DoesNotContain(w.Session.Players, p => p.PlayerId == 2);

        var otherReads = w.ReadAll(other);
        Assert.False(w.Saves.TryLoad(otherReads, SaveWorld.Rules, w.Session, 1, out _, out problem));
        Assert.Contains("already holds", problem);
    }

    [Fact]
    public void A_load_after_shutdown_began_is_refused_with_nothing_loaded()
    {
        var w = new SaveWorld();
        var id = w.Seed();
        var reads = w.ReadAll(id);
        w.Saves.BeginShutdown(w.Tick);

        Assert.False(w.Saves.TryLoad(reads, SaveWorld.Rules, w.Session, 4, out _, out var problem));
        Assert.Contains("shutting down", problem);
        Assert.False(w.Saves.IsHeld(id));
        Assert.DoesNotContain(w.Session.Players, p => p.PlayerId == 4);
    }

    [Fact]
    public void Held_is_a_copy_that_later_loads_dont_change()
    {
        var w = new SaveWorld();
        var a = w.Seed();
        var b = w.Seed(itemId: 11);
        w.Load(a, 1);
        var held = w.Saves.Held;

        w.Load(b, 2);

        Assert.Equal([a], held);
        Assert.Equal(2, w.Saves.Held.Count);
    }

    [Fact]
    public void Release_fires_only_after_the_last_write_settled_and_then_lets_the_items_go()
    {
        var w = new SaveWorld();
        var id = w.Seed(xp: 0);
        var record = w.Load(id, playerId: 3);
        w.Memory.HoldWrites();
        record.Progress.AddExp(5);
        w.Saves.Save(id);
        w.Run();
        w.GiveOre(record);
        w.Saves.Release(id);
        w.Run(10);
        Assert.Empty(w.Releases);
        Assert.True(w.Saves.IsHeld(id));

        w.Memory.ReleaseHeld();
        w.UpdateUntil(() => w.Releases.Count > 0);

        var release = Assert.Single(w.Releases);
        Assert.True(release.Saved);
        Assert.Equal(StoreCall.SetItems, w.Writes(id).Last().Call);
        Assert.False(w.Saves.IsHeld(id));
        Assert.DoesNotContain(w.Session.Players, p => p.PlayerId == 3);
    }

    [Fact]
    public void A_character_whose_writes_stopped_is_released_unsaved_and_stays_held()
    {
        var w = new SaveWorld();
        var id = w.Seed();
        var record = w.Load(id, playerId: 3);
        w.Memory.ForeignWrite(id);
        record.Progress.AddExp(5);
        w.Saves.Save(id);
        w.Run();

        w.Saves.Release(id);
        w.Run();

        Assert.False(Assert.Single(w.Releases).Saved);
        Assert.True(w.Saves.IsHeld(id));
        Assert.Contains(w.Session.Players, p => p.PlayerId == 3);
        var reads = w.ReadAll(id);
        Assert.False(w.Saves.TryLoad(reads, SaveWorld.Rules, w.Session, 9, out _, out _));
    }

    [Fact]
    public void A_release_called_off_before_the_save_settled_keeps_the_character_held_and_the_save_still_lands()
    {
        var w = new SaveWorld();
        var id = w.Seed();
        var record = w.Load(id, playerId: 3);
        w.Memory.HoldWrites();
        w.GiveOre(record);
        w.Saves.Release(id);
        w.Run();

        Assert.True(w.Saves.KeepHeld(id));
        w.Memory.ReleaseHeld();
        w.UpdateUntil(() => w.Saves.IsSettled(id));
        w.Run(5);

        Assert.Empty(w.Releases);
        Assert.True(w.Saves.IsHeld(id));
        Assert.Contains(w.Session.Players, p => p.PlayerId == 3);
        Assert.Equal(StoreCall.SetItems, w.Writes(id).Last().Call);
        Assert.True(w.Writes(id).Last().Stored);
    }

    [Fact]
    public void A_release_cant_be_called_off_once_writing_stopped_or_the_character_was_let_go()
    {
        var w = new SaveWorld();
        var stopped = w.Seed();
        var stoppedRecord = w.Load(stopped, playerId: 3);
        w.Memory.ForeignWrite(stopped);
        stoppedRecord.Progress.AddExp(5);
        w.Saves.Save(stopped);
        w.Run();
        Assert.NotNull(w.Saves.StopReason(stopped));
        Assert.False(w.Saves.KeepHeld(stopped));

        var gone = w.Seed();
        w.Load(gone, playerId: 4);
        w.Saves.Release(gone);
        w.Run();
        Assert.False(w.Saves.KeepHeld(gone));
        Assert.False(w.Saves.KeepHeld(Guid.NewGuid()));
    }

    [Fact]
    public void A_store_answering_success_without_its_answer_stops_writing_instead_of_throwing()
    {
        var w = new SaveWorld(new EmptySuccessStore(new MemoryCharacterStore()));
        var inner = ((EmptySuccessStore)w.Store).Inner;
        var id = Guid.NewGuid();
        inner.Add(
            new CharacterResponse(id, "Tester", CharacterClass.Warrior, null, 5, 0, 55, DateTimeOffset.UnixEpoch, 7),
            new SkillStateResponse(null, [new LearnedSkillState("warrior.rise", 1, [])], [], 7),
            new ItemStateResponse([], [], [], [], SaveWorld.Generator, 7));
        var record = w.Load(id, playerId: 3);
        record.Progress.AddExp(5);

        w.Saves.Save(id);
        w.Run();

        var alert = Assert.Single(w.Alerts);
        Assert.Equal(SaveAlertKind.Refused, alert.Kind);
        Assert.Contains("without its answer", alert.Text);
        Assert.NotNull(w.Saves.StopReason(id));
    }

    /// <summary>A store whose progress writes store and answer success with no value, which no backend answer can be.</summary>
    private sealed class EmptySuccessStore(MemoryCharacterStore inner) : ICharacterStore
    {
        public MemoryCharacterStore Inner { get; } = inner;

        public Task<BackendResult<CharacterResponse>> GetCharacterAsync(Guid id, CancellationToken ct = default) => Inner.GetCharacterAsync(id, ct);

        public Task<BackendResult<SkillStateResponse>> GetSkillsAsync(Guid id, CancellationToken ct = default) => Inner.GetSkillsAsync(id, ct);

        public Task<BackendResult<ItemStateResponse>> GetItemsAsync(Guid id, CancellationToken ct = default) => Inner.GetItemsAsync(id, ct);

        public async Task<BackendResult<CharacterResponse>> SetProgressAsync(Guid id, ProgressRequest progress, CancellationToken ct = default)
        {
            var stored = await Inner.SetProgressAsync(id, progress, ct);
            return stored.IsOk ? BackendResult<CharacterResponse>.Ok(null!, 200) : stored;
        }

        public Task<BackendResult<SkillStateResponse>> SetSkillsAsync(Guid id, SkillStateRequest skills, CancellationToken ct = default) => Inner.SetSkillsAsync(id, skills, ct);

        public Task<BackendResult<ItemStateResponse>> SetItemsAsync(Guid id, ItemStateRequest items, CancellationToken ct = default) => Inner.SetItemsAsync(id, items, ct);

        public Task<BackendResult<NextItemIdResponse>> GetNextItemIdAsync(CancellationToken ct = default) => Inner.GetNextItemIdAsync(ct);
    }

    [Fact]
    public void Shutdown_waits_for_the_queues_up_to_the_timeout_and_logs_what_didnt_settle()
    {
        var w = new SaveWorld(tuning: new SaveTuning { ShutdownTimeoutTicks = 600 });
        var good = w.Seed(xp: 0);
        var bad = w.Seed(xp: 0, itemId: 11);
        var goodRecord = w.Load(good, 1);
        var badRecord = w.Load(bad, 2);
        for (var i = 0; i < 100; i++) w.Memory.Inject(bad, StoreCall.SetProgress, StoreInjection.Fail(BackendFailure.Unreachable));
        goodRecord.Progress.AddExp(5);
        badRecord.Progress.AddExp(5);

        var start = w.Tick;
        w.Saves.BeginShutdown(start);
        w.Run(599);
        Assert.False(w.Saves.ShutdownDone);
        Assert.True(Assert.Single(w.Releases).Saved);
        w.Run();

        Assert.True(w.Saves.ShutdownDone);
        Assert.Equal(start + 600, w.Tick);
        var alert = Assert.Single(w.Alerts, a => a.Kind == SaveAlertKind.UnsettledAtShutdown);
        Assert.Equal(bad, alert.CharacterId);
        Assert.Contains(w.Lines, l => l.Contains(bad.ToString()) && l.Contains("not saved at shutdown"));
        Assert.Equal(5, w.Memory.Stored(good)!.Value.Character.Xp);
    }

    [Fact]
    public void Shutdown_is_done_once_every_queue_settled()
    {
        var w = new SaveWorld();
        var id = w.Seed(xp: 0);
        w.Load(id).Progress.AddExp(5);

        w.Saves.BeginShutdown(w.Tick);
        w.Run();

        Assert.True(w.Saves.ShutdownDone);
        Assert.Empty(w.Alerts);
        Assert.Equal(5, w.Memory.Stored(id)!.Value.Character.Xp);
    }

    [Fact]
    public void A_trade_holds_both_sides_later_writes_until_both_first_phase_writes_settled()
    {
        var w = new SaveWorld();
        var a = w.Seed();
        var b = w.Seed(itemId: 11);
        var ra = w.Load(a, 1);
        var rb = w.Load(b, 2);
        w.Memory.Inject(a, StoreCall.SetItems, StoreInjection.Fail(BackendFailure.Unreachable));
        w.GiveOre(ra);
        w.GiveOre(rb);
        var barrier = w.Saves.BeginTrade(a, b)!;
        // Phase 2 and another change, taken while phase 1 is out.
        Assert.Equal(Ashgate.Combat.Items.ItemRefusal.None, ra.Items.Inventory.TryTake(0, out _));
        Assert.Equal(Ashgate.Combat.Items.ItemRefusal.None, rb.Items.Inventory.TryTake(0, out _));
        rb.Progress.AddExp(4);
        w.Saves.Save(a);
        w.Saves.Save(b);

        w.Run(w.Saves.Tuning.FirstResendDelayTicks - 1);
        Assert.False(barrier.Phase1Settled);
        Assert.Single(w.Writes(b));
        w.Run(10);

        Assert.True(barrier.Phase1Settled);
        Assert.Equal([false, true, true], w.Writes(a).Select(e => e.Stored));
        Assert.Equal([StoreCall.SetItems, StoreCall.SetProgress, StoreCall.SetItems], w.Writes(b).Select(e => e.Call));
        Assert.True(w.Memory.Log.ToList().FindIndex(e => e.Id == a && e.Stored) < w.Memory.Log.ToList().FindIndex(e => e.Id == b && e.Call == StoreCall.SetProgress));
        Assert.Empty(w.Alerts);
    }

    [Fact]
    public void A_side_that_stops_before_its_first_phase_settled_blocks_the_others_later_writes()
    {
        var w = new SaveWorld();
        var a = w.Seed();
        var b = w.Seed(itemId: 11);
        var ra = w.Load(a, 1);
        var rb = w.Load(b, 2);
        w.Memory.ForeignWrite(a);
        w.GiveOre(ra);
        w.GiveOre(rb);
        var barrier = w.Saves.BeginTrade(a, b)!;
        Assert.Equal(Ashgate.Combat.Items.ItemRefusal.None, rb.Items.Inventory.TryTake(0, out _));
        w.Saves.Save(b);

        w.Run(1000);

        Assert.True(barrier.Blocked);
        Assert.Single(w.Writes(b));
        Assert.Contains(w.Alerts, x => x.CharacterId == a && x.Kind == SaveAlertKind.UnexplainedConflict);
        Assert.Contains(w.Alerts, x => x.CharacterId == b && x.Kind == SaveAlertKind.TradeBlocked);
        w.Saves.Release(b);
        w.Run();
        Assert.False(Assert.Single(w.Releases).Saved);
        Assert.Contains(w.Session.Players, p => p.PlayerId == 2);
    }

    [Fact]
    public void Shutdown_doesnt_wait_for_a_side_blocked_for_good_by_a_trade_and_names_the_block()
    {
        var w = new SaveWorld();
        var a = w.Seed();
        var b = w.Seed(itemId: 11);
        var ra = w.Load(a, 1);
        var rb = w.Load(b, 2);
        w.Memory.ForeignWrite(a);
        w.GiveOre(ra);
        w.GiveOre(rb);
        var barrier = w.Saves.BeginTrade(a, b)!;
        Assert.Equal(Ashgate.Combat.Items.ItemRefusal.None, rb.Items.Inventory.TryTake(0, out _));
        w.Saves.Save(b);
        w.Run(1000);
        Assert.True(barrier.Blocked);

        w.Saves.BeginShutdown(w.Tick);
        w.Run();

        Assert.True(w.Saves.ShutdownDone);
        var alert = Assert.Single(w.Alerts, x => x.CharacterId == b && x.Kind == SaveAlertKind.UnsettledAtShutdown);
        Assert.Contains("waits for good", alert.Text);
    }

    [Fact]
    public void A_side_waiting_for_good_behind_a_blocked_trade_cant_start_another()
    {
        var w = new SaveWorld();
        var a = w.Seed();
        var b = w.Seed(itemId: 11);
        var c = w.Seed(itemId: 12);
        w.Load(a, 1);
        var rb = w.Load(b, 2);
        var rc = w.Load(c, 3);
        w.GiveOre(rb);
        w.GiveOre(rc);
        var first = w.Saves.BeginTrade(b, c)!;
        w.Memory.ForeignWrite(c);
        rb.Progress.AddExp(2);
        w.Saves.Save(b);

        w.Run(1000);

        Assert.True(first.Blocked);
        Assert.Contains(w.Alerts, x => x.CharacterId == b && x.Kind == SaveAlertKind.TradeBlocked);
        Assert.Null(w.Saves.BeginTrade(a, b));
        Assert.Null(w.Saves.BeginTrade(b, a));
    }

    [Fact]
    public void A_partner_of_a_side_that_becomes_blocked_picks_up_the_block_and_is_released_unsaved()
    {
        var w = new SaveWorld();
        var a = w.Seed();
        var b = w.Seed(itemId: 11);
        var c = w.Seed(itemId: 12);
        var ra = w.Load(a, 1);
        var rb = w.Load(b, 2);
        var rc = w.Load(c, 3);
        w.GiveOre(rb);
        w.GiveOre(rc);
        var first = w.Saves.BeginTrade(b, c)!;
        w.GiveOre(ra);
        w.GiveOre(rb);
        var second = w.Saves.BeginTrade(a, b)!;
        w.Memory.ForeignWrite(c);

        w.Run(1000);
        w.Saves.Release(a);
        w.Run();

        Assert.True(first.Blocked);
        Assert.True(second.Blocked);
        Assert.Contains(w.Alerts, x => x.CharacterId == b && x.Kind == SaveAlertKind.TradeBlocked);
        Assert.Contains(w.Alerts, x => x.CharacterId == a && x.Kind == SaveAlertKind.TradeBlocked);
        var release = Assert.Single(w.Releases);
        Assert.Equal((a, false), (release.CharacterId, release.Saved));
        Assert.True(w.Saves.IsHeld(a));
    }

    [Fact]
    public void A_trade_needs_two_held_characters_that_still_write()
    {
        var w = new SaveWorld();
        var a = w.Seed();
        w.Load(a);

        Assert.Throws<ArgumentException>(() => w.Saves.BeginTrade(a, a));
        Assert.Null(w.Saves.BeginTrade(a, Guid.NewGuid()));
    }
}
