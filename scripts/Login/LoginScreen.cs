using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Ashgate.BackendClient;
using Godot;

namespace Ashgate.Login;

/// <summary>
/// The boot screens (in <c>Main.tscn</c>, design.md "Connection flow"): dev login by name, then the server select view
/// (the servers in <c>user://online.json</c>, shown even with one), then the account's characters with create, delete
/// (after a confirm) and Enter world, which joins the picked server's town. The character list is read each time the
/// character view opens. Talks only to <see cref="AccountHost.Service"/>. One user action is out at a time (a press
/// while one is out does nothing); item reads for the selected character run beside it, the newest replacing the last.
/// Every call is cancelled when the view changes or the screen leaves the tree, and the cancellation is caught.
/// An <see cref="BackendFailure.Unauthorized"/> answer returns to the login view; logout returns there whatever it answers.
/// Debug builds add a button into the offline test room. Placeholder look and text (PROVENANCE.md).
/// </summary>
public partial class LoginScreen : CanvasLayer
{
    public const string Group = "login_screen";

#if DEBUG
    public const string TestRoomScene = "res://scenes/TestRoom.tscn";
#endif

    public const string LogInAgainText = "Please log in again.";

    public const string EnteringPrefix = "Entering the world as ";

    public enum View { Login, Servers, Select }

    /// <summary>A join failure as the character view shows it: named after the server, so a dead server in a list is clear.</summary>
    public static string OnServer(Online.Hosting.ServerEntry server, string text) => $"{server.Name}: {text}";

    public View Shown { get; private set; } = View.Login;

    /// <summary>True while a login, list, create, delete or logout call is out, or a join (Enter world).</summary>
    public bool Busy { get; private set; }

    /// <summary>The character Enter world is joining as, while the join is out; the list is locked meanwhile.</summary>
    public CharacterResponse? Joining => _join;

    /// <summary>Used when <see cref="ActivationGraceSeconds"/> is negative or not a number.</summary>
    public const double DefaultActivationGraceSeconds = 0.3;

    /// <summary>
    /// How long after the server or character view shows a double-click or Enter on its list is ignored, so the click or
    /// Enter that sent the login (or picked the server) can't also pick a server or enter the world (key repeats never do).
    /// Counted from frame deltas.
    /// </summary>
    [Export] public double ActivationGraceSeconds { get; set; } = DefaultActivationGraceSeconds;

    private CharacterResponse? _join;
    private string? _joinToken;
    private bool _joinAsked;
    private int _joinAttempt;
    // Seconds until the next attempt of a join being retried (Online.Sessions.JoinRetry), or 0 when none waits.
    private double _retryIn;
    private Online.Sessions.JoinBudget _joinBudget = new(0);
    // What a give-up names: the last failed attempt's reason, or the no-answer text once the current attempt's join is out
    // (an earlier failure no longer explains the wait then), or null before either.
    private string? _lastJoinFailure;

    /// <summary>The attempt the join that is out is on (1 for the first), or 0 with no join out.</summary>
    public int JoinAttempt => _join is null ? 0 : _joinAttempt;

    /// <summary>Seconds since the Enter world press, counted from frame deltas, while the join is out; 0 with none out.</summary>
    public double JoinSeconds => _join is null ? 0 : _joinBudget.SpentSeconds;

    /// <summary>The time budget of the join that is out, in seconds, taken at the press; 0 with none out.</summary>
    public double JoinBudgetSeconds => _join is null ? 0 : _joinBudget.TotalSeconds;

    /// <summary>True once the current attempt of the join that is out has sent its join to the town.</summary>
    public bool JoinSent => _join is not null && _joinAsked;

#if DEBUG
    /// <summary>
    /// Test only: the join that is out runs out of budget <paramref name="seconds"/> from now, so a scenario can make it
    /// run out in a known phase (its frames run faster than the network, so a budget set at the press can't).
    /// </summary>
    public void SetJoinBudgetLeftForTest(double seconds)
    {
        var spent = _joinBudget.SpentSeconds;
        _joinBudget = new Online.Sessions.JoinBudget((int)Math.Round((spent + seconds) * 1000));
        _joinBudget.Advance(spent);
    }
#endif

    /// <summary>True while a failed attempt waits to be tried again.</summary>
    public bool JoinRetryWaiting => _join is not null && _retryIn > 0;
    private double _activationGraceLeft;
    private bool _inputEcho;
    private bool _inputDoubleClick;
    private bool _listClickedFirst;
    private bool _serverListClickedFirst;
    private List<Online.Hosting.ServerEntry> _servers = [];
    private Online.Hosting.ServerEntry? _server;

    /// <summary>The servers the server view lists, in list order.</summary>
    public IReadOnlyList<Online.Hosting.ServerEntry> Servers => _servers;

    /// <summary>The server picked on the server view, whose town Enter world joins; null before a pick.</summary>
    public Online.Hosting.ServerEntry? Server => _server;

    public Online.Hosting.ServerEntry? SelectedServer =>
        ServerList.GetSelectedItems() is [var i] && i < _servers.Count ? _servers[i] : null;

#if DEBUG
    /// <summary>Test only: the server the next attempt of the join that is out connects to.</summary>
    public void UseServerForTest(Online.Hosting.ServerEntry server) => _server = server;
#endif

    public Label ServersAccountLabel { get; } = new() { Name = "ServersAccountLabel" };
    public ItemList ServerList { get; } = new() { Name = "ServerList", CustomMinimumSize = new Vector2(360, 120) };
    public Button ChooseServerButton { get; } = new() { Name = "ChooseServerButton", Text = "Choose server" };
    public Button ServersLogoutButton { get; } = new() { Name = "ServersLogoutButton", Text = "Log out" };
    public Label ServersMessage { get; } = new() { Name = "ServersMessage", AutowrapMode = TextServer.AutowrapMode.WordSmart };

    /// <summary>On the character view: the picked server's name.</summary>
    public Label ServerLabel { get; } = new() { Name = "ServerLabel" };

    /// <summary>Back to the server view, still logged in; also ends a join that is out.</summary>
    public Button BackToServersButton { get; } = new() { Name = "BackToServersButton", Text = "Back to servers" };

    public LineEdit NameField { get; } = new() { Name = "NameField", PlaceholderText = "Account name", MaxLength = 16 };
    public Button LoginButton { get; } = new() { Name = "LoginButton", Text = "Log in" };
    public Label LoginMessage { get; } = new() { Name = "LoginMessage", AutowrapMode = TextServer.AutowrapMode.WordSmart };

    /// <summary>The Steam persona name as a hint, shown only while Steam runs (<see cref="Steam.SteamHost"/>).</summary>
    public Label SteamHint { get; } = Hint("", "SteamHint");

    /// <summary>Into the offline test room; null in release builds.</summary>
    public Button? OfflineButton { get; private set; }

    public Label AccountLabel { get; } = new() { Name = "AccountLabel" };
    // AllowReselect: clicking the selected row again picks it again, so a failed item read can be retried.
    public ItemList CharacterList { get; } = new() { Name = "CharacterList", CustomMinimumSize = new Vector2(560, 150), AllowReselect = true };
    public Label Summary { get; } = new() { Name = "Summary", AutowrapMode = TextServer.AutowrapMode.WordSmart };
    public Button EnterWorldButton { get; } = new() { Name = "EnterWorldButton", Text = "Enter world" };
    public Button DeleteButton { get; } = new() { Name = "DeleteButton", Text = "Delete" };
    public Button LogoutButton { get; } = new() { Name = "LogoutButton", Text = "Log out" };
    public Label ConfirmLabel { get; } = new() { Name = "ConfirmLabel", AutowrapMode = TextServer.AutowrapMode.WordSmart };
    public Button ConfirmDeleteButton { get; } = new() { Name = "ConfirmDeleteButton", Text = "Delete for good" };
    public Button CancelDeleteButton { get; } = new() { Name = "CancelDeleteButton", Text = "Keep it" };
    public LineEdit NewNameField { get; } = new() { Name = "NewNameField", PlaceholderText = "New character name", MaxLength = 12 };
    public Button CreateButton { get; } = new() { Name = "CreateButton", Text = "Create" };
    public Label SelectMessage { get; } = new() { Name = "SelectMessage", AutowrapMode = TextServer.AutowrapMode.WordSmart };

    /// <summary>The characters listed, in list order.</summary>
    public IReadOnlyList<CharacterResponse> Characters => _characters;

    public CharacterResponse? Selected => CharacterList.GetSelectedItems() is [var i] && i < _characters.Count ? _characters[i] : null;

    /// <summary>True while the delete confirm row is shown.</summary>
    public bool ConfirmingDelete => _confirmRow.Visible;

    private readonly Control _loginView = new() { Name = "LoginView" };
    private readonly Control _serversView = new() { Name = "ServersView" };
    private readonly Control _selectView = new() { Name = "SelectView" };
    private readonly HBoxContainer _confirmRow = new() { Name = "ConfirmRow", Visible = false };
    private List<CharacterResponse> _characters = [];
    // Item summaries read since the list was last read, so going back to a character doesn't read again.
    private readonly Dictionary<Guid, string> _summaries = [];
    // Characters whose NotFound item read already read the list again; a second NotFound doesn't, so a backend that
    // always answers NotFound for a listed character can't loop. Cleared by the next list read the player starts.
    private readonly HashSet<Guid> _goneRefreshed = [];
    private CharacterResponse? _readNext;
    private double _readInSeconds;

    /// <summary>Used when <see cref="ItemReadDelaySeconds"/> is negative or not a number.</summary>
    public const double DefaultItemReadDelaySeconds = 0.15;

    /// <summary>How long a picked character must stay selected before its items are read, so stepping through the list doesn't send a read per step. Counted from frame deltas, so it holds at any frame rate.</summary>
    [Export] public double ItemReadDelaySeconds { get; set; } = DefaultItemReadDelaySeconds;
    private CharacterResponse? _pendingDelete;
    private CancellationTokenSource _viewCts = new();
    private CancellationTokenSource? _itemsCts;

    private static IAccountService Service => AccountHost.Service;

    public const string ServerSkipLine = "[login] server run: no login screen";

    public override void _Ready()
    {
        // A server process boots Main too (ServerBoot then swaps in the server): no screen is shown and no account call made. The
        // controls made with this node are put under it all the same, so freeing it frees them (left alone they leak at exit).
        if (Online.OnlineArgs.IsServerRun(Online.OnlineArgs.UserArgs()))
        {
            GD.Print(ServerSkipLine);
            Visible = false;
            BuildUi();
            Steam.SteamHost.Changed -= ShowSteamHint;
            SetProcess(false);
            QueueFree();
            return;
        }
        Layer = 20; // under the HUDs, menus and the dev console, which are hidden or closed here
        AddToGroup(Group);
        BuildUi();
        ShowSteamHint();
        ShowLogin("");
        Input.MouseMode = Input.MouseModeEnum.Visible;
        GD.Print($"[login] login screen ready (offline test room button: {(OfflineButton is null ? "no" : "yes")})");
        if (Online.WorldEntry.TakeReturn() is { } back) Returned(back.Message, back.Logout, back.CharacterId, back.Server);
        // Worked out here, behind the screen, instead of at the first connect (a hitch of about 9 frames). Scenario runs skip
        // it: each one boots this screen, and the ones that connect work it out then.
        else if (!Testing.ScenarioRunner.IsTestRun) Callable.From(() => _ = Online.DataVersion.Current).CallDeferred();
    }

    // Back from the town: logged out, or still logged in on the server played on, with the list read again and the
    // character just played selected.
    private async void Returned(string message, bool logout, Guid? played, Online.Hosting.ServerEntry? server)
    {
        if (Service.Account is null)
        {
            ShowLogin(message);
            return;
        }
        if (!logout && server is null)
        {
            ShowServers(Service.Account, message);
            return;
        }
        var ct = _viewCts.Token;
        SetBusy(true);
        LoginMessage.Text = logout ? "Logging out..." : message;
        try
        {
            if (logout)
            {
                var result = await Service.LogoutAsync(ct);
                if (ct.IsCancellationRequested) return;
                if (!result.IsOk) Log("logout", result);
                ShowLogin(result.IsOk || result.Failure == BackendFailure.Unauthorized
                    ? message
                    : $"{message} The server didn't confirm the logout; the next login replaces the session. {FailureText(result.Failure)}");
                return;
            }
            var list = await Service.ListCharactersAsync(ct);
            if (ct.IsCancellationRequested) return;
            if (!list.IsOk)
            {
                Log("list", list);
                ShowLogin(list.Failure == BackendFailure.Unauthorized ? LogInAgainText : $"{message} {FailureText(list.Failure)}");
                return;
            }
            _server = server;
            ShowSelect(Service.Account!, list.Value!, played);
            SelectMessage.Text = message;
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            if (!ct.IsCancellationRequested) SetBusy(false);
        }
    }

    public override void _Process(double delta)
    {
        if (_activationGraceLeft > 0) _activationGraceLeft -= delta;
        if (_join is not null) StepJoin(delta);
        if (_readNext is null) return;
        _readInSeconds -= delta;
        if (_readInSeconds > 0) return;
        var character = _readNext;
        _readNext = null;
        ReadItems(character);
    }

    public override void _EnterTree() => Steam.SteamHost.Changed += ShowSteamHint;

    public override void _ExitTree()
    {
        // A join still out would go on in the autoload connection and hold the character with no town shown.
        if (_join is not null) Online.WorldEntry.Connection(GetTree())?.Quit();
        Steam.SteamHost.Changed -= ShowSteamHint;
        _itemsCts?.Cancel();
        _viewCts.Cancel();
    }

    private void ShowSteamHint()
    {
        var persona = Steam.SteamHost.PersonaName;
        SteamHint.Visible = persona is not null;
        SteamHint.Text = persona is null ? "" : $"Steam: {persona}";
        SteamHint.TooltipText = persona ?? "";
    }

    private void ShowLogin(string message)
    {
        SwitchView(View.Login);
        _characters = [];
        CharacterList.Clear();
        LoginMessage.Text = message;
        FocusLater(NameField, View.Login);
    }

    // The list is read from the file each time, so an edited file shows without a restart; the last pick stays selected.
    private void ShowServers(AccountResponse account, string message = "")
    {
        SwitchView(View.Servers);
        _characters = [];
        CharacterList.Clear();
        ServersAccountLabel.Text = $"Account: {account.Name}";
        ServersMessage.Text = message;
        _serverListClickedFirst = false;
        StartGrace();
        _servers = [.. Online.WorldEntry.Connection(GetTree())?.ReadServers() ?? new Online.Hosting.ClientConfig().Servers];
        ServerList.Clear();
        foreach (var s in _servers) ServerList.AddItem(s.Name);
        var index = _server is { } last ? _servers.IndexOf(last) : -1;
        ServerList.Select(Math.Max(index, 0));
        UpdateButtons();
        FocusLater(ServerList, View.Servers);
    }

    private void StartGrace() =>
        _activationGraceLeft = double.IsFinite(ActivationGraceSeconds) && ActivationGraceSeconds >= 0 ? ActivationGraceSeconds : DefaultActivationGraceSeconds;

    private void ShowSelect(AccountResponse account, IReadOnlyList<CharacterResponse> characters, Guid? select = null)
    {
        SwitchView(View.Select);
        AccountLabel.Text = $"Account: {account.Name}";
        ServerLabel.Text = $"Server: {_server?.Name}";
        SelectMessage.Text = "";
        _goneRefreshed.Clear();
        _listClickedFirst = false;
        StartGrace();
        FillList(characters, select);
        FocusLater(_characters.Count > 0 ? CharacterList : NewNameField, View.Select);
    }

    // Deferred, and only if still shown: a scene change can take the screen out of the tree first.
    private void FocusLater(Control control, View view) => Callable.From(() =>
    {
        if (IsInstanceValid(control) && control.IsVisibleInTree() && Shown == view) control.GrabFocus();
    }).CallDeferred();

    // Cancels every call of the view being left, so none of them touches the next one.
    private void SwitchView(View view)
    {
        _readNext = null;
        _itemsCts?.Cancel();
        _itemsCts?.Dispose();
        _itemsCts = null;
        _viewCts.Cancel();
        _viewCts.Dispose();
        _viewCts = new CancellationTokenSource();
        Shown = view;
        _loginView.Visible = view == View.Login;
        _serversView.Visible = view == View.Servers;
        _selectView.Visible = view == View.Select;
        HideConfirm();
        if (_join is not null) EndJoin("");
        Busy = false;
        UpdateButtons();
    }

    private async void OnLoginPressed()
    {
        if (Busy || Shown != View.Login) return; // a second login while one is out sends nothing
        var name = NameField.Text.StripEdges();
        if (name.Length == 0) return; // a stray Enter in an empty box sends nothing and keeps the message
        var ct = _viewCts.Token;
        SetBusy(true);
        LoginMessage.Text = "Logging in...";
        try
        {
            var login = await Service.DevLoginAsync(name, ct);
            if (ct.IsCancellationRequested) return;
            if (!login.IsOk)
            {
                Log("login", login);
                LoginMessage.Text = login.Failure switch
                {
                    BackendFailure.Invalid => "That name isn't allowed: 3 to 16 letters (A-Z, a-z), digits or _.",
                    BackendFailure.NotFound => "This server has no dev login.",
                    _ => FailureText(login.Failure),
                };
                return;
            }
            // The account is read only from the answer that came back.
            ShowServers(login.Value!);
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) // the service may be disposed at exit first
        {
        }
        finally
        {
            if (!ct.IsCancellationRequested) SetBusy(false);
        }
    }

    // The characters are the same on every server: the pick only says whose town Enter world joins. The list is read here,
    // when the character view opens, so a character deleted elsewhere isn't listed stale and an expired session shows.
    private async void OnChooseServerPressed()
    {
        if (Busy || Shown != View.Servers || SelectedServer is not { } server || Service.Account is not { } account) return;
        var ct = _viewCts.Token;
        SetBusy(true);
        ServersMessage.Text = "Reading characters...";
        try
        {
            var list = await Service.ListCharactersAsync(ct);
            if (ct.IsCancellationRequested) return;
            if (!list.IsOk)
            {
                Log("list", list);
                if (list.Failure == BackendFailure.Unauthorized) ShowLogin(LogInAgainText);
                else ServersMessage.Text = $"The characters couldn't be read. {FailureText(list.Failure)}";
                return;
            }
            _server = server;
            GD.Print($"[login] server picked: entry {_servers.IndexOf(server) + 1} of {_servers.Count}");
            ShowSelect(account, list.Value!);
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            if (!ct.IsCancellationRequested) SetBusy(false);
        }
    }

    private void OnServerActivated(long index)
    {
        // The same guards as the character list's: no key repeat, no double-click whose first click came before the view, no
        // activation inside the grace.
        if (_inputEcho || (_inputDoubleClick && !_serverListClickedFirst) || _activationGraceLeft > 0 || Busy || index < 0 || index >= _servers.Count
            || SelectedServer != _servers[(int)index]) return;
        OnChooseServerPressed();
    }

    // Still logged in: the characters are the account's on every server. Ends a join that is out (SwitchView).
    private void OnBackToServersPressed()
    {
        if (Shown != View.Select || (Busy && _join is null)) return;
        if (Service.Account is not { } account)
        {
            ShowLogin(LogInAgainText);
            return;
        }
        ShowServers(account);
    }

    private async void OnCreatePressed()
    {
        if (Busy || Shown != View.Select) return;
        var name = NewNameField.Text.StripEdges();
        if (name.Length == 0) return; // a second Enter after a create finds the box cleared
        var ct = _viewCts.Token;
        SetBusy(true);
        SelectMessage.Text = "Creating...";
        try
        {
            var created = await Service.CreateCharacterAsync(name, CharacterClass.Warrior, ct);
            if (ct.IsCancellationRequested) return;
            if (!created.IsOk) Log("create", created);
            switch (created.Failure)
            {
                case BackendFailure.None:
                    NewNameField.Text = "";
                    SelectMessage.Text = $"{created.Value!.Name} was created.";
                    await Refresh(created.Value.Id, ct);
                    return;
                case BackendFailure.Unauthorized:
                    ShowLogin(LogInAgainText);
                    return;
                case BackendFailure.Conflict:
                    // An earlier create whose answer was lost may hold the name: the list says.
                    SelectMessage.Text = "That name is taken.";
                    await Refresh(null, ct);
                    if (!ct.IsCancellationRequested
                        && _characters.Find(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)) is { } mine)
                        SelectMessage.Text = $"{mine.Name} is already on this account.";
                    return;
                case BackendFailure.Rejected:
                    SelectMessage.Text = "This account has reached its character limit.";
                    return;
                case BackendFailure.Invalid:
                    SelectMessage.Text = "That name isn't allowed: 3 to 12 letters (A-Z, a-z), digits or _.";
                    return;
                default:
                    // The character may have been created anyway: the list says.
                    SelectMessage.Text = FailureText(created.Failure);
                    await Refresh(null, ct);
                    return;
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            if (!ct.IsCancellationRequested) SetBusy(false);
        }
    }

    private void OnDeletePressed()
    {
        if (Busy || Shown != View.Select || Selected is not { } character) return;
        _pendingDelete = character;
        ConfirmLabel.Text = $"Delete {character.Name}? Its items go with it. This can't be undone.";
        _confirmRow.Visible = true;
        UpdateButtons();
        CancelDeleteButton.GrabFocus(); // Delete just disabled itself; keeping is the safe default
    }

    private async void OnConfirmDeletePressed()
    {
        if (Busy || Shown != View.Select || _pendingDelete is not { } character) return;
        HideConfirm();
        CharacterList.GrabFocus();
        var ct = _viewCts.Token;
        SetBusy(true);
        SelectMessage.Text = $"Deleting {character.Name}...";
        try
        {
            var deleted = await Service.DeleteCharacterAsync(character.Id, ct);
            if (ct.IsCancellationRequested) return;
            if (!deleted.IsOk) Log("delete", deleted);
            if (deleted.Failure == BackendFailure.Unauthorized)
            {
                ShowLogin(LogInAgainText);
                return;
            }
            SelectMessage.Text = deleted.Failure switch
            {
                BackendFailure.None => $"{character.Name} was deleted.",
                BackendFailure.NotFound => $"{character.Name} was already gone.",
                _ => FailureText(deleted.Failure),
            };
            await Refresh(null, ct);
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            if (!ct.IsCancellationRequested) SetBusy(false);
        }
    }

    private void OnCancelDeletePressed()
    {
        HideConfirm();
        UpdateButtons();
        DeleteButton.GrabFocus();
    }

    // Enter world: connect to the town, join with the session token, and once the town answered with the player's state,
    // load the town. The character is taken at the press; the list is locked until the join ends.
    private void OnEnterWorldPressed()
    {
        if (Busy || Shown != View.Select || Selected is not { } character) return;
        // Item reads from the backend stop here: in the world, item state comes only from the game server.
        if (_readNext is { } waiting) Summary.Text = $"{waiting.Name}: items not read.";
        _readNext = null;
        _itemsCts?.Cancel();
        HideConfirm();
        if (Service.SessionToken is not { } token)
        {
            ShowLogin(LogInAgainText);
            return;
        }
        if (_server is null)
        {
            if (Service.Account is { } account) ShowServers(account);
            else ShowLogin(LogInAgainText);
            return;
        }
        if (Online.WorldEntry.Connection(GetTree()) is not { } connection)
        {
            GD.PushError($"[login] no connection node at {Online.WorldEntry.ConnectionPath}");
            SelectMessage.Text = "The game can't connect to the town.";
            return;
        }
        _join = character;
        _joinToken = token;
        _joinAsked = false;
        _joinAttempt = 1;
        _retryIn = 0;
        _lastJoinFailure = null;
        LockList(true);
        SetBusy(true);
        SelectMessage.Text = $"{EnteringPrefix}{character.Name}...";
        GD.Print($"[login] entering the world as character {character.Id}");
        connection.Connect(_server);
        // Read after the connect, which reads the client config; the retries' later reads don't change it.
        _joinBudget = new Online.Sessions.JoinBudget(connection.EnterWorldBudgetMs);
    }

    // Run every frame while a join is out, after the frame's packets were handled, so a goodbye sent with the join's answer
    // stops the town from loading.
    private void StepJoin(double delta)
    {
        if (Online.WorldEntry.Connection(GetTree()) is not { } connection || _join is not { } character || _server is not { } server)
        {
            EndJoin("The game can't connect to the town.");
            return;
        }
        // A dungeon holds the character (the game was closed in it, or lost the town's handoff): the town routed the join back there.
        if (connection.Handoff is { } handoff && connection.JoinResult is null)
        {
            GD.Print($"[login] the town routed the join to the dungeon holding character {character.Id}");
            _join = null;
            _joinToken = null;
            SelectMessage.Text = $"{EnteringPrefix}{character.Name}: {Online.WorldTravel.ToDungeonText}";
            Online.WorldTravel.FromLogin(GetTree(), server, character.Id, handoff);
            return;
        }
        // A join whose answer and state are all in this frame still enters.
        if (_joinBudget.Advance(delta) && !(connection is { Status: Online.ConnectionStatus.Connected, JoinResult.Joined: true, OwnItems: not null, OwnSkills: not null }))
        {
            GD.Print($"[login] Enter world gave up after {_joinBudget.TotalSeconds:0.###} s, on attempt {_joinAttempt} of {Online.Sessions.JoinRetry.MaxAttempts}{(_retryIn > 0 ? " (waiting to try again)" : "")}");
            // Connected with the join not sent yet: neither an earlier failure nor the town explains the wait.
            var reason = connection.Status == Online.ConnectionStatus.Connected && !_joinAsked ? null : _lastJoinFailure;
            EndJoin(OnServer(server, Online.Sessions.ConnectionText.GaveUp(reason, _joinBudget.TotalSeconds)));
            return;
        }
        if (_retryIn > 0)
        {
            _retryIn -= delta;
            if (_retryIn > 0) return;
            _retryIn = 0;
            _joinAsked = false;
            GD.Print($"[login] entering the world as character {character.Id}, attempt {_joinAttempt} of {Online.Sessions.JoinRetry.MaxAttempts}");
            connection.Connect(server);
            return;
        }
        if (connection.JoinResult is { Joined: false } refused)
        {
            if (Online.Sessions.JoinRetry.ShouldRetry(_joinAttempt, Online.Sessions.JoinEnd.JoinRefused, refusal: refused.Refusal))
            {
                GD.Print($"[login] the town refused the join: {refused.Refusal}; trying again");
                RetryLater(connection, character, Online.Sessions.ConnectionText.JoinRefused(refused.Refusal));
                return;
            }
            JoinRefused(character, refused.Refusal);
            return;
        }
        switch (connection.Status)
        {
            case Online.ConnectionStatus.Connecting:
                return;
            case Online.ConnectionStatus.Connected:
                if (!_joinAsked)
                {
                    _joinAsked = true;
                    _lastJoinFailure = Online.Sessions.ConnectionText.JoinNoAnswer;
                    if (!connection.SendJoin(_joinToken!, character.Id)) EndJoin("The join couldn't be sent. Try again.");
                    return;
                }
                if (connection.JoinResult is not { } joined || connection.OwnItems is not { } items || connection.OwnSkills is not { } skills) return;
                var tree = GetTree();
                _join = null;
                _joinToken = null;
                if (!Online.WorldEntry.Enter(tree, server, joined, items, skills, out var problem))
                {
                    GD.PushError($"[login] the town can't be shown: {problem}");
                    EndJoin("The town can't be shown. Try again.");
                }
                return;
            default:
                var text = connection.StatusText.Length > 0 ? connection.StatusText : Online.Sessions.ConnectionText.Lost;
                var (end, goodbye) = HowItEnded(connection);
                if (Online.Sessions.JoinRetry.ShouldRetry(_joinAttempt, end, goodbye))
                {
                    GD.Print($"[login] attempt {_joinAttempt} ended ({end}{(end == Online.Sessions.JoinEnd.Goodbye ? $" {goodbye}" : "")}); trying again");
                    RetryLater(connection, character, text);
                    return;
                }
                EndJoin(OnServer(server, text));
                return;
        }
    }

    private static (Online.Sessions.JoinEnd End, Online.Protocol.DisconnectReason Goodbye) HowItEnded(Online.ClientConnection connection) =>
        connection switch
        {
            { Goodbye: { } bye } => (Online.Sessions.JoinEnd.Goodbye, bye.Reason),
            { Refusal: not null } => (Online.Sessions.JoinEnd.HelloRefused, default),
            { Status: Online.ConnectionStatus.Failed, StatusText: Online.Sessions.ConnectionText.JoinNoAnswer } => (Online.Sessions.JoinEnd.JoinTimedOut, default),
            { Status: Online.ConnectionStatus.Failed } => (Online.Sessions.JoinEnd.CouldNotConnect, default),
            _ => (Online.Sessions.JoinEnd.Lost, default),
        };

    // The connection is closed and opened again after the policy's delay; the list stays locked and the screen busy meanwhile.
    private void RetryLater(Online.ClientConnection connection, CharacterResponse character, string why)
    {
        connection.Quit();
        _retryIn = Online.Sessions.JoinRetry.DelayAfter(_joinAttempt);
        _joinAttempt++;
        _lastJoinFailure = why;
        SelectMessage.Text = OnServer(_server!, $"{why} Trying again ({_joinAttempt} of {Online.Sessions.JoinRetry.MaxAttempts})...");
    }

    private void JoinRefused(CharacterResponse character, Online.Protocol.JoinRefusal refusal)
    {
        GD.Print($"[login] the town refused the join: {refusal}");
        switch (refusal)
        {
            case Online.Protocol.JoinRefusal.BadSession:
                EndJoin("");
                ShowLogin(LogInAgainText);
                _ = DropSession();
                return;
            case Online.Protocol.JoinRefusal.NotYourCharacter or Online.Protocol.JoinRefusal.CharacterGone:
                // Deleted elsewhere: the list says what is left.
                EndJoin($"{character.Name} is no longer on this account.");
                _ = RefreshAfterGone(_viewCts.Token);
                return;
            default:
                EndJoin(OnServer(_server!, Online.Sessions.ConnectionText.JoinRefused(refusal)));
                return;
        }
    }

    // The town says the session is no good: log it out (the answer doesn't matter), so the login view holds none. Busy
    // meanwhile, so a new login can't be logged out by it.
    private async System.Threading.Tasks.Task DropSession()
    {
        SetBusy(true);
        try
        {
            var result = await Service.LogoutAsync(CancellationToken.None);
            if (!result.IsOk) Log("logout", result);
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            if (IsInstanceValid(this) && IsInsideTree()) SetBusy(false);
        }
    }

    // Ends the join that is out (the connection says goodbye if it is still up) and unlocks the screen.
    private void EndJoin(string message)
    {
        _join = null;
        _joinToken = null;
        _retryIn = 0;
        Online.WorldEntry.Connection(GetTree())?.Quit();
        LockList(false);
        SetBusy(false);
        if (message.Length > 0) SelectMessage.Text = message;
    }

    private void LockList(bool locked)
    {
        CharacterList.MouseFilter = locked ? Control.MouseFilterEnum.Ignore : Control.MouseFilterEnum.Stop;
        CharacterList.FocusMode = locked ? Control.FocusModeEnum.None : Control.FocusModeEnum.All;
    }

    // _Input sees each event before the GUI does, so these describe the event that activated the list.
    public override void _Input(InputEvent @event)
    {
        _inputEcho = @event.IsEcho();
        if (@event is not InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } press)
        {
            if (@event is InputEventKey) _inputDoubleClick = false;
            return;
        }
        _inputDoubleClick = press.DoubleClick;
        if (press.DoubleClick) return;
        _listClickedFirst = On(CharacterList, press.Position);
        _serverListClickedFirst = On(ServerList, press.Position);
    }

    private static bool On(Control control, Vector2 viewportPosition) => control.IsVisibleInTree()
        && new Rect2(Vector2.Zero, control.Size).HasPoint(control.GetGlobalTransformWithCanvas().AffineInverse() * viewportPosition);

    private void OnCharacterActivated(long index)
    {
        // ItemList activates on key repeats too (Godot 4.8 item_list.cpp): only a fresh press enters the world. It also
        // takes any press flagged as a double-click, so the pair's first click must have landed on the list since it showed.
        if (_inputEcho || (_inputDoubleClick && !_listClickedFirst) || _activationGraceLeft > 0 || Busy || index < 0 || index >= _characters.Count || Selected?.Id != _characters[(int)index].Id) return;
        OnEnterWorldPressed();
    }

    // A click on the list's empty area may clear the selection without ItemSelected.
    private void OnListEmptyClicked(Vector2 position, long button)
    {
        if (Selected is null) StopItemRead();
        UpdateButtons();
    }

    // The message line of the view shown, for the calls both logged-in views make.
    private Label MessageLine => Shown == View.Servers ? ServersMessage : SelectMessage;

    private async void OnLogoutPressed()
    {
        if (Busy || Shown == View.Login) return;
        var ct = _viewCts.Token;
        SetBusy(true);
        MessageLine.Text = "Logging out...";
        try
        {
            var result = await Service.LogoutAsync(ct);
            if (ct.IsCancellationRequested) return;
            if (!result.IsOk) Log("logout", result);
            ShowLogin(result.IsOk || result.Failure == BackendFailure.Unauthorized
                ? "Logged out."
                : $"The server didn't confirm the logout; the next login replaces the session. {FailureText(result.Failure)}");
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            if (!ct.IsCancellationRequested) SetBusy(false);
        }
    }

#if DEBUG
    private async void OnOfflinePressed()
    {
        if (Busy) return; // a login still out would leave the service logged in behind the test room
        // From the server or character view, the session is logged out first: the test room never plays online, so it holds none.
        if (Shown != View.Login && Service.Account is not null)
        {
            var ct = _viewCts.Token;
            SetBusy(true);
            MessageLine.Text = "Logging out...";
            try
            {
                var result = await Service.LogoutAsync(ct);
                if (ct.IsCancellationRequested) return;
                if (!result.IsOk) Log("logout", result);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            finally
            {
                if (!ct.IsCancellationRequested) SetBusy(false);
            }
        }
        var err = SceneCache.ChangeTo(GetTree(), TestRoomScene);
        if (err != Error.Ok) GD.PushError($"[login] could not open {TestRoomScene}: {err}");
    }
#endif

    // A list read as its own busy action, for a character found gone outside one. False if the list wasn't read.
    private async System.Threading.Tasks.Task<bool> RefreshAfterGone(CancellationToken ct)
    {
        SetBusy(true);
        try
        {
            return await Refresh(null, ct, afterGone: true);
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
            return false;
        }
        finally
        {
            if (!ct.IsCancellationRequested) SetBusy(false);
        }
    }

    // Reads the list again after a change; keeps the old list on a failure. True if the list was read.
    private async System.Threading.Tasks.Task<bool> Refresh(Guid? select, CancellationToken ct, bool afterGone = false)
    {
        var list = await Service.ListCharactersAsync(ct);
        if (ct.IsCancellationRequested) return false;
        if (list.IsOk)
        {
            if (!afterGone) _goneRefreshed.Clear();
            // Read after the answer: the player may have picked another character while the list was read.
            FillList(list.Value!, select ?? Selected?.Id);
            return true;
        }
        Log("list", list);
        if (list.Failure == BackendFailure.Unauthorized)
        {
            ShowLogin(LogInAgainText);
            return false;
        }
        SelectMessage.Text += $" The list couldn't be read again. {FailureText(list.Failure)}";
        return false;
    }

    private void FillList(IReadOnlyList<CharacterResponse> characters, Guid? select)
    {
        _characters = [.. characters];
        _summaries.Clear();
        CharacterList.Clear();
        foreach (var c in _characters) CharacterList.AddItem(LineOf(c));
        var index = select is { } id ? _characters.FindIndex(c => c.Id == id) : -1;
        if (index < 0 && _characters.Count > 0) index = 0;
        if (index >= 0)
        {
            CharacterList.Select(index);
            Choose(index, immediate: true);
        }
        else
        {
            StopItemRead();
            HideConfirm();
            Summary.Text = "No characters yet. Create one below.";
        }
        UpdateButtons();
    }

    private void OnCharacterSelected(long index)
    {
        if (_join is not null) return; // the list is locked while a join is out
        Choose(index, immediate: false);
    }

    // A list read selects at once; the player's picks wait until the selection settles.
    private void Choose(long index, bool immediate)
    {
        if (index < 0 || index >= _characters.Count) return;
        if (_pendingDelete is { } pending && pending.Id != _characters[(int)index].Id) HideConfirm();
        var character = _characters[(int)index];
        if (_summaries.TryGetValue(character.Id, out var summary))
        {
            StopItemRead();
            Summary.Text = summary;
        }
        else if (immediate)
        {
            StopItemRead();
            ReadItems(character);
        }
        else
        {
            StopItemRead();
            _readNext = character;
            _readInSeconds = double.IsFinite(ItemReadDelaySeconds) && ItemReadDelaySeconds >= 0 ? ItemReadDelaySeconds : DefaultItemReadDelaySeconds;
            Summary.Text = $"{character.Name}: reading items...";
        }
        UpdateButtons();
    }

    // Cancels the item read that is out; with no current read, a late answer or its cancel can't change the summary.
    private void StopItemRead()
    {
        _readNext = null;
        _itemsCts?.Cancel();
        _itemsCts?.Dispose();
        _itemsCts = null;
    }

    // The selected character's worn gear and waiting chests, from the player's item read (chest contents are hidden).
    private async void ReadItems(CharacterResponse character)
    {
        _itemsCts?.Cancel();
        _itemsCts?.Dispose();
        var mine = _itemsCts = CancellationTokenSource.CreateLinkedTokenSource(_viewCts.Token);
        var ct = mine.Token;
        var viewCt = _viewCts.Token;
        Summary.Text = $"{character.Name}: reading items...";
        // Cancelled by Enter world (not by a newer read or a view change): say so instead of "reading" for good.
        void Cancelled()
        {
            if (ReferenceEquals(_itemsCts, mine) && !viewCt.IsCancellationRequested) Summary.Text = $"{character.Name}: items not read.";
        }
        try
        {
            var items = await Service.GetItemsAsync(character.Id, ct);
            if (ct.IsCancellationRequested)
            {
                Cancelled();
                return;
            }
            if (items.IsOk)
            {
                Summary.Text = _summaries[character.Id] = SummaryOf(character, items.Value!);
                return;
            }
            Log("items", items);
            if (items.Failure == BackendFailure.Unauthorized)
            {
                ShowLogin(LogInAgainText);
                return;
            }
            if (items.Failure == BackendFailure.NotFound)
            {
                if (!_goneRefreshed.Contains(character.Id))
                {
                    // Deleted elsewhere (the same account on another PC): the list says what is left.
                    SelectMessage.Text = $"{character.Name} is no longer on this account.";
                    if (Busy) return;
                    // Added before the read: its answer re-reads this character's items, and that NotFound must stop.
                    _goneRefreshed.Add(character.Id);
                    if (!await RefreshAfterGone(viewCt))
                    {
                        _goneRefreshed.Remove(character.Id);
                        if (!viewCt.IsCancellationRequested && Selected?.Id == character.Id)
                            Summary.Text = $"{character.Name}: items can't be read now.";
                    }
                    return;
                }
                // The list read after the first NotFound still lists it: it is here, its items aren't readable.
                SelectMessage.Text = $"{character.Name}'s items can't be read now.";
            }
            Summary.Text = $"{character.Name}: items can't be read now. {FailureText(items.Failure)}";
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
            Cancelled();
        }
    }

    private void HideConfirm()
    {
        _pendingDelete = null;
        _confirmRow.Visible = false;
    }

    private void SetBusy(bool busy)
    {
        Busy = busy;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var none = Selected is null;
        LoginButton.Disabled = Busy;
        CreateButton.Disabled = Busy;
        LogoutButton.Disabled = Busy;
        EnterWorldButton.Disabled = Busy || none;
        DeleteButton.Disabled = Busy || none || ConfirmingDelete;
        ConfirmDeleteButton.Disabled = Busy;
        ChooseServerButton.Disabled = Busy || SelectedServer is null;
        ServersLogoutButton.Disabled = Busy;
        // A join may wait on a dead server for long: going back ends it.
        BackToServersButton.Disabled = Busy && _join is null;
        if (OfflineButton is not null) OfflineButton.Disabled = Busy;
    }

    public static string LineOf(CharacterResponse c) => $"{c.Name} · {c.Class} · level {c.Level} · {BranchOf(c.AdvancedClass)}";

    public static string BranchOf(string? advancedClass) => advancedClass switch
    {
        null => "no branch",
        nameof(AdvancedBranch.BranchA) => "Branch A",
        nameof(AdvancedBranch.BranchB) => "Branch B",
        _ => advancedClass,
    };

    public static string SummaryOf(CharacterResponse character, ItemStateResponse items)
    {
        var catalog = Ashgate.Items.ItemLibrary.Current.Catalog;
        var worn = items.Equipment.Select(e =>
        {
            var name = catalog.TryGet(e.Item.DefinitionId, out var data) && data.Name.Length > 0 ? data.Name : e.Item.DefinitionId;
            return e.Item.Level > 0 ? $"{name} +{e.Item.Level}" : name;
        }).ToList();
        var gear = worn.Count == 0 ? "nothing" : string.Join(", ", worn);
        return $"{character.Name}: wearing {gear} · reward chests waiting: {items.PendingChests.Count}";
    }

    public static string FailureText(BackendFailure failure) => failure switch
    {
        BackendFailure.Unreachable => "Can't reach the server. Try again.",
        BackendFailure.Unauthorized => LogInAgainText,
        _ => $"Something went wrong ({failure}). Try again.",
    };

    private static void Log(string op, AccountResult result) => GD.Print($"[login] {op}: {result.Failure} {result.Detail}");

    private void BuildUi()
    {
        var back = new ColorRect { Name = "Back", Color = new Color(0.05f, 0.05f, 0.07f) };
        back.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(back);

        foreach (var view in new[] { _loginView, _serversView, _selectView })
        {
            view.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            view.MouseFilter = Control.MouseFilterEnum.Ignore;
            AddChild(view);
        }

        var login = Panel(_loginView, 360);
        login.AddChild(Title("Ashgate"));
        login.AddChild(SteamHint);
        // One line, cut with an ellipsis; the tooltip has the whole name (labels ignore the mouse by default).
        SteamHint.AutowrapMode = TextServer.AutowrapMode.Off;
        SteamHint.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        SteamHint.MouseFilter = Control.MouseFilterEnum.Pass;
        login.AddChild(NameField);
        login.AddChild(Hint("Dev login. 3 to 16 letters (A-Z, a-z), digits or _. A new name makes a new account."));
        login.AddChild(LoginButton);
        login.AddChild(LoginMessage);
        // Enter keeps the box in edit mode, so after a refused name the player can type again at once.
        NameField.KeepEditingOnTextSubmit = true;
        NewNameField.KeepEditingOnTextSubmit = true;
        NameField.TextSubmitted += _ => OnLoginPressed();
        LoginButton.Pressed += OnLoginPressed;

        var servers = Panel(_serversView, 400);
        servers.AddChild(Title("Servers"));
        servers.AddChild(ServersAccountLabel);
        servers.AddChild(ServerList);
        var serverActions = new HBoxContainer { Name = "ServerActions" };
        serverActions.AddThemeConstantOverride("separation", 10);
        serverActions.AddChild(ChooseServerButton);
        serverActions.AddChild(ServersLogoutButton);
        servers.AddChild(serverActions);
        servers.AddChild(ServersMessage);
        ServerList.ItemSelected += _ => UpdateButtons();
        ServerList.EmptyClicked += (_, _) => UpdateButtons();
        ServerList.ItemActivated += OnServerActivated;
        ChooseServerButton.Pressed += OnChooseServerPressed;
        ServersLogoutButton.Pressed += OnLogoutPressed;

        var select = Panel(_selectView, 600);
        select.AddChild(Title("Characters"));
        select.AddChild(AccountLabel);
        select.AddChild(ServerLabel);
        select.AddChild(CharacterList);
        select.AddChild(Summary);
        var actions = new HBoxContainer { Name = "Actions" };
        actions.AddThemeConstantOverride("separation", 10);
        actions.AddChild(EnterWorldButton);
        actions.AddChild(DeleteButton);
        actions.AddChild(BackToServersButton);
        actions.AddChild(LogoutButton);
        select.AddChild(actions);
        BackToServersButton.Pressed += OnBackToServersPressed;
        _confirmRow.AddThemeConstantOverride("separation", 10);
        ConfirmLabel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _confirmRow.AddChild(ConfirmLabel);
        _confirmRow.AddChild(ConfirmDeleteButton);
        _confirmRow.AddChild(CancelDeleteButton);
        select.AddChild(_confirmRow);
        select.AddChild(new HSeparator());
        var create = new HBoxContainer { Name = "CreateRow" };
        create.AddThemeConstantOverride("separation", 10);
        NewNameField.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        create.AddChild(NewNameField);
        create.AddChild(new Label { Name = "ClassLabel", Text = "Class: Warrior" });
        create.AddChild(CreateButton);
        select.AddChild(create);
        select.AddChild(Hint("3 to 12 letters (A-Z, a-z), digits or _. Names are unique across all players, ignoring case."));
        select.AddChild(SelectMessage);
        CharacterList.ItemSelected += OnCharacterSelected;
        CharacterList.ItemActivated += OnCharacterActivated;
        CharacterList.EmptyClicked += OnListEmptyClicked;
        EnterWorldButton.Pressed += OnEnterWorldPressed;
        DeleteButton.Pressed += OnDeletePressed;
        ConfirmDeleteButton.Pressed += OnConfirmDeletePressed;
        CancelDeleteButton.Pressed += OnCancelDeletePressed;
        LogoutButton.Pressed += OnLogoutPressed;
        NewNameField.TextSubmitted += _ => OnCreatePressed();
        CreateButton.Pressed += OnCreatePressed;

#if DEBUG
        OfflineButton = new Button { Name = "OfflineButton", Text = "Offline test room" };
        OfflineButton.Pressed += OnOfflinePressed;
        // Bottom left, outside the panels, so it is there on every view.
        AddChild(OfflineButton);
        OfflineButton.GrowVertical = Control.GrowDirection.Begin;
        OfflineButton.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.BottomLeft, Control.LayoutPresetMode.Minsize, 24);
#endif
    }

    private static VBoxContainer Panel(Control view, float width)
    {
        var center = new CenterContainer { Name = "Center", MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        view.AddChild(center);
        var panel = new PanelContainer { Name = "Panel" };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.09f, 0.09f, 0.11f, 0.97f),
            ContentMarginLeft = 24, ContentMarginRight = 24, ContentMarginTop = 18, ContentMarginBottom = 18,
        });
        center.AddChild(panel);
        var box = new VBoxContainer { Name = "Box", CustomMinimumSize = new Vector2(width, 0) };
        box.AddThemeConstantOverride("separation", 10);
        panel.AddChild(box);
        return box;
    }

    private static Label Title(string text)
    {
        var label = new Label { Name = "Title", Text = text, HorizontalAlignment = HorizontalAlignment.Center };
        label.AddThemeFontSizeOverride("font_size", 26);
        return label;
    }

    private static Label Hint(string text, string name = "Hint")
    {
        var label = new Label { Name = name, Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        label.AddThemeColorOverride("font_color", new Color(0.62f, 0.62f, 0.66f));
        label.AddThemeFontSizeOverride("font_size", 13);
        return label;
    }
}
