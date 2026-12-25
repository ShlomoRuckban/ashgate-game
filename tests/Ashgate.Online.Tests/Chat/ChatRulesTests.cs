using System.Numerics;
using Ashgate.Online.Chat;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Chat;

public class ChatRulesTests
{
    private const long Ana = 1, Bram = 2, Cato = 3, Dov = 4, Eli = 5;

    private sealed class Parties : IPartyLookup
    {
        private readonly List<long[]> _parties = [];

        public Parties With(params long[] members)
        {
            _parties.Add(members);
            return this;
        }

        public IReadOnlyCollection<long> MembersOf(long playerId) => _parties.FirstOrDefault(p => p.Contains(playerId)) ?? [];
    }

    private sealed class Mutes(params long[] muted) : IMuteLookup
    {
        public List<(long Player, long Tick)> Asked { get; } = [];

        public bool IsMuted(long playerId, long tick)
        {
            Asked.Add((playerId, tick));
            return muted.Contains(playerId);
        }
    }

    private static readonly ChatLimits Limits = new();

    private static ChatSender Sender(long id) => new(id, $"p{id}");

    private static ChatContext At(long tick, Dictionary<long, Vector3>? positions = null) => new(tick) { Positions = positions };

    private static ChatDelivery Single(ChatResult result)
    {
        Assert.Equal(ChatRefusal.None, result.Refusal);
        return Assert.Single(result.Deliveries);
    }

    private static Dictionary<long, Vector3> Town(params (long Id, float X)[] players) =>
        players.ToDictionary(p => p.Id, p => new Vector3(p.X, 0f, 0f));

    [Fact]
    public void Nearby_reaches_a_player_at_the_range_edge_and_not_one_just_past_it()
    {
        var rules = new ChatRules(ChatPlace.Town, new Parties());
        var range = rules.Limits.NearbyRange;
        Assert.Equal(30f, range);
        var town = Town((Ana, 0f), (Bram, range), (Cato, range + 0.01f), (Dov, -range / 2));

        var delivery = Single(rules.Send(Sender(Ana), ChatChannel.Nearby, "hi", At(0, town)));
        Assert.Equal(new ChatLineMessage(ChatChannel.Nearby, "p1", "hi"), delivery.Line);
        Assert.Equal([Ana, Bram, Dov], delivery.Recipients.Order());
    }

    [Fact]
    public void Nearby_measures_in_three_dimensions_from_the_servers_positions()
    {
        var rules = new ChatRules(ChatPlace.Town, new Parties());
        var town = new Dictionary<long, Vector3> { [Ana] = new(10f, 5f, 10f), [Bram] = new(10f + 18f, 5f + 24f, 10f), [Cato] = new(10f, 5f + 30.5f, 10f) };
        Assert.Equal([Ana, Bram], Single(rules.Send(Sender(Ana), ChatChannel.Nearby, "hi", At(0, town))).Recipients.Order());
    }

    [Fact]
    public void A_party_line_reaches_every_member_wherever_they_stand_in_town_and_nobody_else()
    {
        var rules = new ChatRules(ChatPlace.Town, new Parties().With(Ana, Cato, Eli).With(Bram, Dov));
        var town = Town((Ana, 0f), (Bram, 1f), (Cato, 500f), (Dov, 2f), (Eli, 9000f));

        var delivery = Single(rules.Send(Sender(Ana), ChatChannel.Party, "pull the lever", At(0, town)));
        Assert.Equal(ChatChannel.Party, delivery.Line.Channel);
        Assert.Equal([Ana, Cato, Eli], delivery.Recipients.Order());
    }

    [Fact]
    public void A_party_line_from_a_player_in_no_party_is_refused()
    {
        var rules = new ChatRules(ChatPlace.Town, new Parties().With(Bram, Dov));
        Assert.Equal(ChatRefusal.NotInParty, rules.Send(Sender(Ana), ChatChannel.Party, "anyone?", At(0, Town((Ana, 0f)))).Refusal);
    }

    [Theory]
    [InlineData(ChatChannel.Nearby)]
    [InlineData(ChatChannel.Party)]
    public void A_dungeon_line_reaches_only_the_party_whatever_channel_it_names(ChatChannel channel)
    {
        var rules = new ChatRules(ChatPlace.Dungeon, new Parties().With(Ana, Bram, Cato).With(Dov, Eli));
        // A dungeon passes no positions: nearby means nothing there.
        var delivery = Single(rules.Send(Sender(Bram), channel, "boss next", At(0)));
        Assert.Equal(new ChatLineMessage(ChatChannel.Party, "p2", "boss next"), delivery.Line);
        Assert.Equal([Ana, Bram, Cato], delivery.Recipients.Order());
    }

    [Fact]
    public void A_solo_dungeon_line_goes_back_to_its_sender()
    {
        var rules = new ChatRules(ChatPlace.Dungeon, new Parties());
        Assert.Equal([Ana], Single(rules.Send(Sender(Ana), ChatChannel.Party, "alone", At(0))).Recipients);
    }

    [Fact]
    public void A_nearby_line_from_a_player_the_town_has_no_position_for_is_refused()
    {
        var rules = new ChatRules(ChatPlace.Town, new Parties());
        Assert.Equal(ChatRefusal.NotInWorld, rules.Send(Sender(Ana), ChatChannel.Nearby, "hi", At(0, Town((Bram, 0f)))).Refusal);
        Assert.Equal(ChatRefusal.NotInWorld, rules.Send(Sender(Ana), ChatChannel.Nearby, "hi", At(1)).Refusal);
    }

    [Fact]
    public void A_line_over_the_length_is_refused_and_one_at_it_is_sent()
    {
        var rules = new ChatRules(ChatPlace.Dungeon, new Parties());
        Assert.Equal(200, rules.Limits.MaxMessageChars);
        Assert.True(rules.Send(Sender(Ana), ChatChannel.Party, new string('a', 200), At(0)).Ok);
        Assert.Equal(ChatRefusal.TooLong, rules.Send(Sender(Bram), ChatChannel.Party, new string('a', 201), At(0)).Refusal);
    }

    [Fact]
    public void Length_counts_characters_not_bytes_or_utf16_units_after_the_outer_whitespace()
    {
        var rules = new ChatRules(ChatPlace.Dungeon, new Parties());
        // 200 four-byte characters (400 UTF-16 units, 800 bytes) are 200 characters.
        var emoji = string.Concat(Enumerable.Repeat("\U0001F600", 200));
        Assert.True(rules.Send(Sender(Ana), ChatChannel.Party, emoji, At(0)).Ok);
        Assert.True(rules.Send(Sender(Bram), ChatChannel.Party, "   " + new string('a', 200) + "  ", At(0)).Ok);
        Assert.Equal(ChatRefusal.TooLong, rules.Send(Sender(Cato), ChatChannel.Party, emoji + "\U0001F600", At(0)).Refusal);
    }

    [Fact]
    public void A_line_is_sent_trimmed()
    {
        var rules = new ChatRules(ChatPlace.Dungeon, new Parties());
        Assert.Equal("a  b", Single(rules.Send(Sender(Ana), ChatChannel.Party, "  a  b ", At(0))).Line.Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\u3000")]
    public void An_empty_line_is_refused(string text)
    {
        var rules = new ChatRules(ChatPlace.Dungeon, new Parties());
        Assert.Equal(ChatRefusal.Empty, rules.Send(Sender(Ana), ChatChannel.Party, text, At(0)).Refusal);
    }

    [Theory]
    [InlineData("a\nb")]
    [InlineData("tab\there")]
    [InlineData("bell\u0007")]
    [InlineData("\u0000")]
    [InlineData("del\u007f")]
    [InlineData("c1\u0085")]
    [InlineData("rtl \u202Eoverride")]
    [InlineData("bom\uFEFF")]
    [InlineData("line\u2028sep")]
    [InlineData("para\u2029sep")]
    public void A_line_with_control_or_format_characters_is_refused(string text)
    {
        var rules = new ChatRules(ChatPlace.Dungeon, new Parties());
        Assert.Equal(ChatRefusal.ControlCharacters, rules.Send(Sender(Ana), ChatChannel.Party, text, At(0)).Refusal);
    }

    [Fact]
    public void A_line_with_a_lone_surrogate_is_refused()
    {
        // Not inline data: xunit's test case serialization replaces a lone surrogate.
        var rules = new ChatRules(ChatPlace.Dungeon, new Parties());
        Assert.Equal(ChatRefusal.ControlCharacters, rules.Send(Sender(Ana), ChatChannel.Party, "lone \uD800 surrogate", At(0)).Refusal);
        Assert.Equal(ChatRefusal.ControlCharacters, rules.Send(Sender(Bram), ChatChannel.Party, "end \uDC00", At(0)).Refusal);
    }

    [Theory]
    [InlineData("family \U0001F468\u200D\U0001F469\u200D\U0001F467")]
    [InlineData("می\u200Cخواهم")]
    [InlineData("héllo ✓ Ünïcödé")]
    public void Joiners_and_ordinary_unicode_are_allowed(string text)
    {
        var rules = new ChatRules(ChatPlace.Dungeon, new Parties());
        Assert.True(rules.Send(Sender(Ana), ChatChannel.Party, text, At(0)).Ok);
    }

    /// <summary>The text of a code point, repeated (keeps invisible characters out of the source as raw characters).</summary>
    private static string S(int codePoint, int times = 1) => string.Concat(Enumerable.Repeat(char.ConvertFromUtf32(codePoint), times));

    public static TheoryData<string> Invisible() =>
    [
        S(0x200D),
        S(0x200C) + S(0x200D),
        S(0x3164),
        S(0x115F) + S(0x1160),
        S(0xFFA0),
        S(0x2800, 3),
        " " + S(0x0301) + " ",
        S(0x20DD),
        S(0x3164) + " " + S(0x200D) + S(0x0336),
    ];

    [Theory]
    [MemberData(nameof(Invisible))]
    public void A_line_with_no_visible_character_is_empty(string text)
    {
        var rules = new ChatRules(ChatPlace.Dungeon, new Parties());
        Assert.Equal(ChatRefusal.Empty, rules.Send(Sender(Ana), ChatChannel.Party, text, At(0)).Refusal);
    }

    [Fact]
    public void Too_many_combining_marks_on_one_character_are_refused()
    {
        var rules = new ChatRules(ChatPlace.Dungeon, new Parties());
        Assert.Equal(4, rules.Limits.MaxCombiningMarks);
        Assert.Equal(ChatRefusal.TooManyMarks, rules.Send(Sender(Ana), ChatChannel.Party, "a" + S(0x0336, 50), At(0)).Refusal);
        Assert.Equal(ChatRefusal.TooManyMarks, rules.Send(Sender(Bram), ChatChannel.Party, "a" + S(0x0336, 5), At(0)).Refusal);
        // Joiners between the marks don't restart the count.
        Assert.Equal(ChatRefusal.TooManyMarks, rules.Send(Sender(Cato), ChatChannel.Party, "a" + string.Concat(Enumerable.Repeat(S(0x0336) + S(0x200D), 5)), At(0)).Refusal);
        Assert.True(rules.Send(Sender(Dov), ChatChannel.Party, "a" + S(0x0336, 4) + "b" + S(0x0336, 4), At(0)).Ok);
    }

    public static TheoryData<string> Visible() =>
    [
        S(0x1F44D) + S(0xFE0F),
        "e" + S(0x0301),
        S(0xE9),
        S(0xE000),
        S(0x0378),
        "a" + S(0x3164),
    ];

    [Theory]
    [MemberData(nameof(Visible))]
    public void Emoji_accents_private_use_and_unassigned_code_points_go_through(string text)
    {
        var rules = new ChatRules(ChatPlace.Dungeon, new Parties());
        Assert.True(rules.Send(Sender(Ana), ChatChannel.Party, text, At(0)).Ok);
    }

    [Fact]
    public void Tag_characters_are_refused_so_subdivision_flags_are_too()
    {
        var rules = new ChatRules(ChatPlace.Dungeon, new Parties());
        var england = S(0x1F3F4) + S(0xE0067) + S(0xE0062) + S(0xE0065) + S(0xE006E) + S(0xE0067) + S(0xE007F);
        Assert.Equal(ChatRefusal.ControlCharacters, rules.Send(Sender(Ana), ChatChannel.Party, england, At(0)).Refusal);
        Assert.Equal(ChatRefusal.ControlCharacters, rules.Send(Sender(Bram), ChatChannel.Party, "a" + S(0xE0020), At(0)).Refusal);
    }

    [Fact]
    public void A_sixth_line_inside_the_rate_window_is_refused_and_one_after_it_goes_out()
    {
        var rules = new ChatRules(ChatPlace.Dungeon, new Parties());
        Assert.Equal(5, rules.Limits.MaxPerWindow);
        Assert.Equal(600, rules.Limits.RateWindowTicks);
        var ana = Sender(Ana);
        for (var i = 0; i < 5; i++) Assert.True(rules.Send(ana, ChatChannel.Party, $"line {i}", At(i * 100)).Ok);
        Assert.Equal(ChatRefusal.RateLimited, rules.Send(ana, ChatChannel.Party, "sixth", At(599)).Refusal);
        // The window slides: at tick 600 the first line (tick 0) has left it.
        Assert.True(rules.Send(ana, ChatChannel.Party, "sixth again", At(600)).Ok);
        Assert.Equal(ChatRefusal.RateLimited, rules.Send(ana, ChatChannel.Party, "seventh", At(650)).Refusal);
    }

    [Fact]
    public void Refused_lines_count_against_the_rate_and_each_sender_has_its_own_window()
    {
        var rules = new ChatRules(ChatPlace.Dungeon, new Parties());
        var ana = Sender(Ana);
        rules.Send(ana, ChatChannel.Party, "", At(0));
        rules.Send(ana, ChatChannel.Party, new string('a', 201), At(1));
        rules.Send(ana, ChatChannel.Party, "a" + S(0x07), At(2));
        rules.Send(ana, ChatChannel.Party, "a" + S(0x0336, 5), At(3));
        Assert.True(rules.Send(ana, ChatChannel.Party, "fifth", At(4)).Ok);
        Assert.Equal(ChatRefusal.RateLimited, rules.Send(ana, ChatChannel.Party, "sixth", At(5)).Refusal);
        Assert.True(rules.Send(Sender(Bram), ChatChannel.Party, "mine", At(5)).Ok);
    }

    [Fact]
    public void A_sender_carried_to_an_earlier_clock_is_not_locked_out()
    {
        var rules = new ChatRules(ChatPlace.Dungeon, new Parties());
        rules.Commands.Register("leave", _ => []);
        var ana = Sender(Ana);
        for (var i = 0; i < 5; i++) Assert.True(rules.Send(ana, ChatChannel.Party, $"line {i}", At(1_000_000 + i)).Ok);
        for (var i = 0; i < 10; i++) Assert.True(rules.Send(ana, ChatChannel.Party, "/leave", At(1_000_000 + i)).Ok);
        Assert.Equal(ChatRefusal.RateLimited, rules.Send(ana, ChatChannel.Party, "sixth", At(1_000_005)).Refusal);
        Assert.True(rules.Send(ana, ChatChannel.Party, "after the handoff", At(10)).Ok);
        Assert.True(rules.Send(ana, ChatChannel.Party, "/leave", At(10)).Ok);
        // The fresh window still counts on the new clock.
        for (var i = 0; i < 4; i++) Assert.True(rules.Send(ana, ChatChannel.Party, $"again {i}", At(11 + i)).Ok);
        Assert.Equal(ChatRefusal.RateLimited, rules.Send(ana, ChatChannel.Party, "sixth again", At(20)).Refusal);
    }

    [Fact]
    public void Commands_have_their_own_rate_window_apart_from_chat_lines()
    {
        var rules = new ChatRules(ChatPlace.Dungeon, new Parties());
        Assert.Equal(10, rules.Limits.MaxCommandsPerWindow);
        Assert.Equal(600, rules.Limits.CommandWindowTicks);
        var ran = 0;
        rules.Commands.Register("invite", _ => { ran++; return []; });
        var ana = Sender(Ana);
        for (var i = 0; i < 5; i++) Assert.True(rules.Send(ana, ChatChannel.Party, "/invite x", At(i)).Ok);
        Assert.True(rules.Send(ana, ChatChannel.Party, "hi", At(5)).Ok);
        // Refused and unknown commands count in the command window too.
        Assert.True(rules.Send(ana, ChatChannel.Party, "/nothing", At(6)).Ok);
        Assert.Equal(ChatRefusal.ControlCharacters, rules.Send(ana, ChatChannel.Party, "/invite" + S(0x07), At(7)).Refusal);
        for (var i = 0; i < 3; i++) Assert.True(rules.Send(ana, ChatChannel.Party, " /invite x", At(8 + i)).Ok);
        Assert.Equal(8, ran);
        Assert.Equal(ChatRefusal.RateLimited, rules.Send(ana, ChatChannel.Party, "/invite x", At(599)).Refusal);
        Assert.Equal(8, ran);
        for (var i = 0; i < 4; i++) Assert.True(rules.Send(ana, ChatChannel.Party, $"line {i}", At(100 + i)).Ok);
        Assert.Equal(ChatRefusal.RateLimited, rules.Send(ana, ChatChannel.Party, "sixth line", At(200)).Refusal);
        Assert.True(rules.Send(ana, ChatChannel.Party, "/invite x", At(600)).Ok);
    }

    [Fact]
    public void A_muted_sender_is_refused_for_lines_and_commands_unless_the_command_allows_it()
    {
        var mutes = new Mutes(Ana);
        var rules = new ChatRules(ChatPlace.Town, new Parties().With(Ana, Bram), mutes: mutes);
        var seen = new List<ChatCommand>();
        rules.Commands.Register("leave", c => { seen.Add(c); return []; }, allowWhenMuted: true);
        rules.Commands.Register("invite", c => { seen.Add(c); return []; });
        var town = Town((Ana, 0f), (Bram, 1f));

        Assert.Equal(ChatRefusal.Muted, rules.Send(Sender(Ana), ChatChannel.Nearby, "hi", At(42, town)).Refusal);
        Assert.Equal(ChatRefusal.Muted, rules.Send(Sender(Ana), ChatChannel.Party, "hi", At(43, town)).Refusal);
        Assert.Equal((Ana, 43L), mutes.Asked[^1]);
        Assert.Equal(ChatRefusal.Muted, rules.Send(Sender(Ana), ChatChannel.Nearby, "/invite Bram", At(44, town)).Refusal);
        Assert.Empty(seen);
        Assert.True(rules.Send(Sender(Ana), ChatChannel.Nearby, "/leave", At(45, town)).Ok);
        Assert.True(Assert.Single(seen).SenderMuted);

        Assert.True(rules.Send(Sender(Bram), ChatChannel.Nearby, "hi", At(46, town)).Ok);
        Assert.True(rules.Send(Sender(Bram), ChatChannel.Nearby, "/invite Ana", At(47, town)).Ok);
        Assert.False(seen[^1].SenderMuted);
    }

    [Fact]
    public void A_command_reaches_its_handler_with_its_arguments_and_its_lines_are_the_result()
    {
        var rules = new ChatRules(ChatPlace.Town, new Parties());
        ChatCommand? seen = null;
        var answer = ChatRules.SystemLine(Bram, "Ana invites you to a party.");
        rules.Commands.Register("invite", c => { seen = c; return [answer]; });

        var result = rules.Send(Sender(Ana), ChatChannel.Party, "  /Invite   Bram  now ", At(7));
        Assert.Equal(ChatRefusal.None, result.Refusal);
        Assert.Equal([answer], result.Deliveries);
        Assert.Equal(new ChatCommand(Ana, "p1", "invite", ["Bram", "now"], 7), seen);
    }

    [Fact]
    public void A_command_without_arguments_has_none_and_a_command_never_reaches_chat()
    {
        var rules = new ChatRules(ChatPlace.Town, new Parties());
        ChatCommand? seen = null;
        rules.Commands.Register("trade", c => { seen = c; return []; });
        var result = rules.Send(Sender(Ana), ChatChannel.Nearby, "/trade", At(0, Town((Ana, 0f), (Bram, 1f))));
        Assert.True(result.Ok);
        Assert.Empty(result.Deliveries);
        Assert.Empty(seen!.Arguments);
    }

    [Theory]
    [InlineData("/dance", "dance")]
    [InlineData("/Dance wildly", "dance")]
    public void An_unknown_command_answers_the_sender_with_a_system_line(string text, string name)
    {
        var rules = new ChatRules(ChatPlace.Town, new Parties().With(Ana, Bram));
        rules.Commands.Register("invite", _ => throw new InvalidOperationException("not this one"));

        var delivery = Single(rules.Send(Sender(Ana), ChatChannel.Nearby, text, At(0, Town((Ana, 0f), (Bram, 1f)))));
        Assert.Equal(new ChatLineMessage(ChatChannel.System, "", ChatRules.UnknownCommandText(name)), delivery.Line);
        Assert.Equal([Ana], delivery.Recipients);
    }

    [Fact]
    public void A_command_name_with_a_non_ascii_character_is_unknown_even_if_it_lower_cases_to_a_known_one()
    {
        var rules = new ChatRules(ChatPlace.Town, new Parties());
        rules.Commands.Register("kick", _ => throw new InvalidOperationException("not this one"));
        var kelvin = char.ConvertFromUtf32(0x212A);
        Assert.Equal("k", kelvin.ToLowerInvariant());
        var delivery = Single(rules.Send(Sender(Ana), ChatChannel.Nearby, "/" + kelvin + "ick Bram", At(0, Town((Ana, 0f)))));
        Assert.Equal(new ChatLineMessage(ChatChannel.System, "", ChatRules.UnknownCommandText(kelvin + "ick")), delivery.Line);
        Assert.Equal([Ana], delivery.Recipients);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("  /  ")]
    [InlineData("/ invite Bram")]
    public void A_slash_without_a_command_name_right_after_it_answers_with_its_own_system_line(string text)
    {
        var rules = new ChatRules(ChatPlace.Town, new Parties());
        rules.Commands.Register("invite", _ => throw new InvalidOperationException("not this one"));
        var delivery = Single(rules.Send(Sender(Ana), ChatChannel.Nearby, text, At(0, Town((Ana, 0f)))));
        Assert.Equal(new ChatLineMessage(ChatChannel.System, "", ChatRules.NoCommandNameText), delivery.Line);
        Assert.Equal([Ana], delivery.Recipients);
    }

    [Fact]
    public void A_system_line_goes_to_one_player()
    {
        var delivery = ChatRules.SystemLine(Cato, "Your bag is full.");
        Assert.Equal(new ChatLineMessage(ChatChannel.System, "", "Your bag is full."), delivery.Line);
        Assert.Equal([Cato], delivery.Recipients);
    }

    [Fact]
    public void A_system_channel_from_a_caller_is_refused()
    {
        var rules = new ChatRules(ChatPlace.Town, new Parties());
        Assert.Equal(ChatRefusal.WrongChannel, rules.Send(Sender(Ana), ChatChannel.System, "hi", At(0, Town((Ana, 0f)))).Refusal);
        Assert.Equal(ChatRefusal.WrongChannel, rules.Send(Sender(Bram), (ChatChannel)99, "hi", At(0, Town((Bram, 0f)))).Refusal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Invite")]
    [InlineData("in vite")]
    [InlineData("/invite")]
    public void A_command_name_must_be_lower_case_letters_digits_or_underscore(string name)
    {
        var commands = new ChatCommands();
        Assert.Throws<ArgumentException>(() => commands.Register(name, _ => []));
        Assert.Throws<ArgumentException>(() => commands.Register(new string('a', ChatCommands.MaxNameLength + 1), _ => []));
    }

    [Fact]
    public void A_command_registered_twice_is_refused()
    {
        var commands = new ChatCommands();
        commands.Register("kick", _ => []);
        Assert.Throws<ArgumentException>(() => commands.Register("kick", _ => []));
        Assert.Equal(["kick"], commands.Names);
    }

    [Fact]
    public void Limits_out_of_range_fall_back_or_are_capped()
    {
        var bad = new ChatLimits
        {
            MaxMessageChars = 0, MaxPerWindow = -3, RateWindowTicks = 0, MaxCommandsPerWindow = 0, CommandWindowTicks = -1, MaxCombiningMarks = 0,
            NearbyRange = float.NaN,
        }.Sanitized();
        Assert.Equal(Limits, bad);
        var negative = new ChatLimits { NearbyRange = -1f }.Sanitized();
        Assert.Equal(ChatLimits.DefaultNearbyRange, negative.NearbyRange);
        Assert.Equal(ChatLimits.DefaultNearbyRange, new ChatLimits { NearbyRange = float.PositiveInfinity }.Sanitized().NearbyRange);
        var huge = new ChatLimits
        {
            MaxMessageChars = int.MaxValue, MaxPerWindow = int.MaxValue, RateWindowTicks = int.MaxValue, MaxCommandsPerWindow = int.MaxValue,
            CommandWindowTicks = int.MaxValue, MaxCombiningMarks = int.MaxValue, NearbyRange = 1e9f,
        }.Sanitized();
        Assert.Equal(new ChatLimits
        {
            MaxMessageChars = ChatLimits.MaxMaxMessageChars,
            MaxPerWindow = ChatLimits.MaxMaxPerWindow,
            RateWindowTicks = ChatLimits.MaxRateWindowTicks,
            MaxCommandsPerWindow = ChatLimits.MaxMaxCommandsPerWindow,
            CommandWindowTicks = ChatLimits.MaxRateWindowTicks,
            MaxCombiningMarks = ChatLimits.MaxMaxCombiningMarks,
            NearbyRange = ChatLimits.MaxNearbyRange,
        }, huge);
    }

    [Fact]
    public void Tuned_limits_are_used()
    {
        var rules = new ChatRules(ChatPlace.Town, new Parties(), new ChatLimits { MaxMessageChars = 10, MaxPerWindow = 2, RateWindowTicks = 60, NearbyRange = 5f });
        var ana = Sender(Ana);
        var town = Town((Ana, 0f), (Bram, 5f), (Cato, 6f));
        Assert.Equal([Ana, Bram], Single(rules.Send(ana, ChatChannel.Nearby, "0123456789", At(0, town))).Recipients.Order());
        Assert.Equal(ChatRefusal.TooLong, rules.Send(ana, ChatChannel.Nearby, "0123456789a", At(1, town)).Refusal);
        Assert.Equal(ChatRefusal.RateLimited, rules.Send(ana, ChatChannel.Nearby, "x", At(59, town)).Refusal);
        Assert.True(rules.Send(ana, ChatChannel.Nearby, "x", At(60, town)).Ok);
    }

    [Fact]
    public void The_longest_line_the_rules_allow_fits_the_wire_in_its_widest_characters()
    {
        var widest = string.Concat(Enumerable.Repeat("\U0001F600", ChatLimits.MaxMaxMessageChars));
        Assert.True(MessageCodec.TryEncode(new ChatSendMessage(ChatChannel.Party, widest), out _, out var r1), $"{r1}");
        var rules = new ChatRules(ChatPlace.Dungeon, new Parties(), new ChatLimits { MaxMessageChars = int.MaxValue });
        var delivery = Single(rules.Send(Sender(Ana), ChatChannel.Party, widest, At(0)));
        Assert.True(MessageCodec.TryEncode(delivery.Line, out _, out var r2), $"{r2}");
    }

    [Fact]
    public void A_line_just_over_the_highest_cap_in_its_widest_characters_still_reaches_the_rules()
    {
        var over = S(0x1F600, ChatLimits.MaxMaxMessageChars + 1);
        Assert.True(MessageCodec.TryEncode(new ChatSendMessage(ChatChannel.Party, "  " + over + "  "), out var packet, out var refusal), $"{refusal}");
        var decoded = Assert.IsType<ChatSendMessage>(MessageCodec.Decode(packet).Message);
        var rules = new ChatRules(ChatPlace.Dungeon, new Parties(), new ChatLimits { MaxMessageChars = ChatLimits.MaxMaxMessageChars });
        Assert.Equal(ChatRefusal.TooLong, rules.Send(Sender(Ana), decoded.Channel, decoded.Text, At(0)).Refusal);
    }

    [Fact]
    public void A_line_over_the_rules_but_within_the_wire_reaches_the_rules_and_gets_their_reason()
    {
        Assert.True(MessageCodec.TryEncode(new ChatSendMessage(ChatChannel.Party, new string('a', 201)), out var packet, out _));
        var decoded = Assert.IsType<ChatSendMessage>(MessageCodec.Decode(packet).Message);
        var rules = new ChatRules(ChatPlace.Dungeon, new Parties());
        Assert.Equal(ChatRefusal.TooLong, rules.Send(Sender(Ana), decoded.Channel, decoded.Text, At(0)).Refusal);
    }

    [Fact]
    public void The_wire_refuses_a_system_channel_from_a_client_and_a_refusal_of_none()
    {
        Assert.False(MessageCodec.TryEncode(new ChatSendMessage(ChatChannel.System, "hi"), out _, out var r1));
        Assert.Equal(RefusalReason.OutOfRange, r1);
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(new byte[] { (byte)MessageKind.ChatSend, (byte)ChatChannel.System, 0, 0 }).Refusal);

        Assert.False(MessageCodec.TryEncode(new ChatRefusedMessage(ChatRefusal.None), out _, out var r2));
        Assert.Equal(RefusalReason.OutOfRange, r2);
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(new byte[] { (byte)MessageKind.ChatRefused, 0 }).Refusal);
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(new byte[] { (byte)MessageKind.ChatRefused, 99 }).Refusal);
    }

    [Fact]
    public void Chat_kinds_use_ids_20_to_29_and_only_the_send_comes_from_a_client()
    {
        var chat = new[] { MessageKind.ChatSend, MessageKind.ChatLine, MessageKind.ChatRefused };
        Assert.All(chat, k => Assert.InRange((byte)k, 20, 29));
        Assert.True(MessageCatalog.Protocol.Find((byte)MessageKind.ChatSend)!.ClientMaySend);
        Assert.False(MessageCatalog.Protocol.Find((byte)MessageKind.ChatLine)!.ClientMaySend);
        Assert.False(MessageCatalog.Protocol.Find((byte)MessageKind.ChatRefused)!.ClientMaySend);
    }
}
