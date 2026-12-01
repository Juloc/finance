namespace Finance.Shares;

/// <summary>What a person reaches through a share. <see cref="Read"/> is the reading of the shared account's own rows; the others are the four things a person who may change can do (ARCHITECTURE 17.2).</summary>
public enum SharedAction { Read, Book, Split, Categorise, Note }

/// <summary>The modes of a share, and <b>the one table</b> that says what each may do. Finanzen narrows DATA-03's "read and change": nothing else than the four writes below is ever allowed through a share (no import, rollback, bank, delete, share).</summary>
public static class Narrowing
{
    public const string Viewer = "viewer", Editor = "editor", Owner = "owner";
    public static readonly string[] Modes = [Viewer, Editor];

    /// <summary>The writes a person who may change can do on a shared account.</summary>
    public static readonly SharedAction[] Writes = [SharedAction.Book, SharedAction.Split, SharedAction.Categorise, SharedAction.Note];

    public static bool Allows(string mode, SharedAction action) =>
        mode == Owner || (action == SharedAction.Read ? mode is Viewer or Editor : mode == Editor && Writes.Contains(action));
}

/// <summary>Marks a route that also works on a shared account, with the action it needs. A route without this mark is the person's own rows only, which every route was until milestone 8: <c>ShareNarrowingTests</c> reads the marks of the running app and holds them to a list.</summary>
public sealed record SharedRoute(SharedAction Action);

public static class SharedRoutes
{
    public static TBuilder SharedAction<TBuilder>(this TBuilder builder, SharedAction action) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new SharedRoute(action));
}

/// <summary>Marks the routes that manage sharing itself (invite, accept, who has my account): the share-aware routes of the rest of the app carry <see cref="SharedRoute"/> instead.</summary>
public sealed record SharingRoute;

/// <summary>
/// Declares on a service that a person who was given a share may call it (what <c>.SharedAction()</c> said of a route in 0.x), and with which right. A service without it is the person's own rows only, which every service was until
/// milestone 8 (ARCHITECTURE 17): the tests read the declarations of the running app and hold them to a list, and the service itself resolves the owner through <see cref="Access"/> or the shared views.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class GuestMayAttribute(SharedAction action) : Attribute
{
    public SharedAction Action { get; } = action;
}
