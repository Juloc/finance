using System.Reflection;
using Base.Core;
using Base.Service;
using Finance.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>Fixes of the review "AI gate and core" (docs/reviews/2026-12-13-ai-core.md): what the tool door sees of a service is its <see cref="ServiceInfo"/>.</summary>
public class AiCoreFixTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static bool Derives(Type t, Type open)
    {
        for (var b = t.BaseType; b is not null; b = b.BaseType)
            if (b.IsGenericType && b.GetGenericTypeDefinition() == open) return true;
        return false;
    }

    private static IEnumerable<Type> Services() => typeof(FinanzenHost).Assembly.GetTypes().Where(t => t is { IsAbstract: false, IsClass: true } && t.BaseType is not null);

    private object Resolve(Type t) => app.Services.GetRequiredService(t);

    /// <summary>AI-2: a read through a store is a read for the tool gate (a token that may not write sees it, nothing is asked for it).</summary>
    [Fact]
    public void A_read_tool_over_a_store_is_an_Op_Read()
    {
        FinanceApp.SkipIfMissing();
        var reads = Services().Where(t => Derives(t, typeof(StoreRead<,>))).ToList();
        Assert.NotEmpty(reads);
        foreach (var t in reads)
        {
            var info = (ServiceInfo)t.GetProperty("Info")!.GetValue(Resolve(t))!;
            Assert.True(info.Op == Op.Read, $"{t.Name} is {info.Op}");
            Assert.Equal(Danger.None, info.Danger);
        }
    }

    /// <summary>AI-1: the base records a tool write (change line, statement, undo) only for <see cref="Op.Write"/>; so no tool may be an Execute wrapper that writes.</summary>
    [Fact]
    public void No_write_wrapper_is_a_tool()
    {
        var wrappers = Services().Where(t => Derives(t, typeof(StoreWrite<,>)) && t.GetCustomAttribute<ToolAttribute>() is not null).Select(t => t.Name).ToList();
        Assert.Empty(wrappers);
    }

    /// <summary>AI-11: a bulk write tells the base what it changed (before and after of every booking), so "what my AI did" can show it.</summary>
    [Fact]
    public async Task A_bulk_note_tells_the_base_what_it_changed()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("aicore" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync("Konto Journal");
        var day = DateTime.Now.AddDays(-2).ToString("yyyy-MM-dd");
        var ids = new List<Guid>();
        for (var i = 0; i < 2; i++)
        {
            ids.Add(await p.BookingAsync(account, day, -(i + 1), "Laden Journal"));
        }

        await using var request = app.Services.CreateAsyncScope();
        var sp = request.ServiceProvider;
        var scope = sp.GetRequiredService<RequestScope>();
        var read = await sp.GetRequiredService<ICallerReader>().ReadAsync(scope.Sql, p.Cookie[(p.Cookie.IndexOf('=') + 1)..], false, CancellationToken.None);
        scope.UseCaller(read.Caller!);
        var journal = new AiChangeJournal();
        scope.NextWrite = new WriteHooks(Journal: journal);
        var done = await scope.Run(sp.GetRequiredService<NoteBookings>(), new NoteBulk([.. ids], "Notiz Journal"), CancellationToken.None);
        Assert.True(done.Ok, done.Error?.Code);
        Assert.Equal(2, journal.Changes.Count);
        Assert.All(journal.Changes, ch => { Assert.Equal("booking", ch.Entity); Assert.Equal("Notiz Journal", ch.After!["note"]!.GetValue<string>()); Assert.NotEqual("Notiz Journal", ch.Before!["note"]?.GetValue<string>()); });
    }
}
