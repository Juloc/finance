using Base.Ui;
using Base.Core;
using Finance.Bookings;
using Finance.Expected;

namespace Finance.Pages;

/// <summary>A row of the day list: the booking, the balance at the end of its day (the same on every row of the day; the head of the day reads it from the first), whether the list shows the account of each row, and whether its day is the one the list opens at (the first day that is not in the future: its head holds the anchor <c>#today</c>).</summary>
public sealed record BRow(BookingDto B, Finance.Bookings.DayBalance? End, string Currency, bool ShowAccount, bool Today = false, ExpectedItem? Plan = null, Finance.Bookings.DayBalance? Expected = null)
{
    /// <summary>Whether the head of this row's day carries the warning that not every account has a balance: one day of the whole list does.</summary>
    public bool Warn { get; init; }

    /// <summary>The other booking of the pair this line stands for alone (it is folded away): selecting the line means both.</summary>
    public Guid? Pair { get; init; }

    /// <summary>The account's small sign and name, when it is one of the person's own.</summary>
    public AccountMark? Mark { get; init; }

    public DateOnly Day => B.Day ?? DateOnly.MinValue;

    /// <summary>A row of what contracts and budgets expect: the booking it stands for is drawn from the item (nothing is stored of it), and it opens its contract or budget.</summary>
    public static BRow OfPlan(ExpectedItem i, bool showAccount, Finance.Bookings.DayBalance? expected, BookingNames? names = null) => new(
        new BookingDto(i.RefId, i.AccountId ?? Guid.Empty, "expected", i.Day, null, null, MoneyJson.Text(i.Amount), i.Currency, i.Label, "", "", false, null, null, false, null, i.CategoryId, null, null, false, null, [], false, null, null, Names: names) { Value = i.Amount },
        null, i.Currency, showAccount, false, i, expected);
}

/// <summary>
/// The look of one booking in a list, written straight into the buffer (no object per row; PERF-04): the round mark (the merchant's picture, else the category's symbol on its colour, else the first letter), the title, the line under
/// it with the quiet marks, and on a wide screen the category as a chip and the account before the amount (the phone keeps the category as the mark). The days are <see cref="DayList{TRow}"/> of the base; this is
/// what stands in them, for the page and for the part that adds days in place.
/// </summary>
public static class BookingRows
{
    public const string Css = "p/BookingList.css";

    public static DayList<BRow> List(IReadOnlyList<BRow> rows, DateOnly today, string id, DayMore? earlier, DayMore? later, bool fragment, TableSelection<BRow>? selection, IComponent? empty, bool selectInBar = false, bool dense = true, bool cards = false, bool folded = false) =>
        new(rows, static r => r.Day, "bookings.label", static (ref Html h, BRow r) => Title(ref h, r))
        {
            // cards of two lines only (a narrow column) have no column for the category: it stands behind the purpose at every width
            Sub = dense ? static (ref Html h, BRow r) => Sub(ref h, r) : static (ref Html h, BRow r) => { Sub(ref h, r); SubCategory(ref h, r); },
            Dense = dense,
            // Buchungen itself (cards): each day's head above its card, square marks, the line that parts what is planned
            HeadAbove = cards,
            Square = cards,
            DividerKey = cards ? "bookings.planned" : null,
            WithDate = cards,
            // a list of one account has no column for the account
            Columns = rows.Count > 0 && rows[0].ShowAccount ? [new("booking.category", static (ref Html h, BRow r) => CategoryCell(ref h, r), DayColumnWidth.Wide), new("booking.account", static (ref Html h, BRow r) => AccountCell(ref h, r), DayColumnWidth.Wide)]
                : [new("booking.category", static (ref Html h, BRow r) => CategoryCell(ref h, r), DayColumnWidth.Wide)],
            // where the columns do not show (a phone), the category stands behind the purpose
            SubHiddenInColumns = static (ref Html h, BRow r) => SubCategory(ref h, r),
            Amount = static (ref Html h, BRow r) => Amount(ref h, r),
            Lead = cards ? static (ref Html h, BRow r) => Lead(ref h, r.B, square: true) : static (ref Html h, BRow r) => Lead(ref h, r.B),
            Link = static (ref Html h, BRow r) => { if (r.Plan is { } plan) { h.Class("day-plan"u8); h.SetUrl(Attr.Href, plan.Source switch { ExpectedGenerator.BudgetSource => "/budgets/", ExpectedGenerator.PlannedSource => "/planned/", ExpectedGenerator.CardSource => "/accounts/", ExpectedGenerator.TransferSource => "/transfers/", _ => "/contracts/" }, plan.RefId, plan.Source == ExpectedGenerator.CardSource ? CardWords.Part : plan.Source == ExpectedGenerator.TransferSource ? "/edit" : ""); } else h.SetUrl(Attr.Href, "/bookings/", r.B.Id); },
            // a linked transfer is one quiet line: it counts nowhere
            Quiet = static r => r.B.IsIgnored,
            Selectable = static r => r.Plan is null,
            // inside a row that folds open there is less room: an expected balance stands as its figure (in the look of an expected one), the row already says "later"
            DayValue = folded ? static (ref Html h, IReadOnlyList<BRow> all, int from, int count) => EndOfDay(ref h, all[from], "{amount}")
                : static (ref Html h, IReadOnlyList<BRow> all, int from, int count) => EndOfDay(ref h, all[from]),
            Today = today, Earlier = earlier, Later = later, Fragment = fragment, Selection = selection, Empty = empty, Id = id, SelectInBar = selectInBar,
        };

    public static void Title(ref Html h, BRow r)
    {
        var b = r.B;
        if (r.Plan is { Source: ExpectedGenerator.BudgetSource } budget) { h.T("booking.budget_of", ("name", budget.Label), ("left", PlanText.Money(h, -budget.Amount, budget.Currency))); return; }
        if (Linked(b))
        {
            var (own, partner) = (b.Names!.Account, b.Names.Partner!);
            var leaves = b.Value < 0;
            // over several accounts both stand, from where to where; on one account's list only the other side
            // grey, not slanted: a slanted line reads as an ignored booking
            h.Open(Tag.Span); h.Class("muted"u8);
            if (r.ShowAccount && own is not null) h.T("booking.transfer.between", ("from", leaves ? own : partner), ("to", leaves ? partner : own));
            else h.T(leaves ? "booking.transfer.out_to" : "booking.transfer.in_from", "name", partner);
            h.Close(Tag.Span);
            return;
        }
        if (b.Counterparty.Length > 0) h.Text(Name(b));
        else if (b.PurposeShown.Length > 0) h.Text(b.PurposeShown);
        else h.T("booking.no_name");
    }

    /// <summary>The name a page shows for a booking: its merchant's name, else the bank's text cleaned (CounterpartyName); the stored text is unchanged.</summary>
    public static string Name(BookingDto b) => b.Names?.Merchant is null && b.Names?.ProviderPayment is { Length: > 0 } paid ? CounterpartyName.Display(paid) : CounterpartyName.Shown(b.Names?.Merchant, b.Counterparty);

    private static void Sub(ref Html h, BRow r)
    {
        var b = r.B;
        var first = true;
        if (Linked(b)) { h.T("booking.transfer"); return; }
        if (r.Plan is { } plan)
        {
            // what comes by itself: its source in one word, and "überfällig" when its day has passed
            Dot(ref h, ref first); h.T(plan.Source == ExpectedGenerator.TransferSource ? "booking.transfer_mark" : plan.Source == ExpectedGenerator.CardSource ? "booking.card_mark" : plan.Source == ExpectedGenerator.PlannedSource ? "booking.planned_mark" : plan.Source == ExpectedGenerator.BudgetSource ? "booking.budget_mark" : plan.Amount > 0 ? "booking.income_mark" : "booking.contract_mark");
            if (plan.About) { Dot(ref h, ref first); h.T("planned.about"); }
            if (plan.Late) { Dot(ref h, ref first); h.T("booking.late"); }
            if (AccountOf(r) is not null && r.Mark is { } from) { h.Open(Tag.Span); h.Class("day-sub-low"u8); h.Text(" "); from.InLine().Write(ref h); h.Close(Tag.Span); }
            return;
        }
        // the mark of a noted row comes first: the line is cut at its end, never the mark
        if (b.Status == "pending") { Dot(ref h, ref first); Badge.Write(ref h, b.EndedAt is null ? "booking.pending" : "booking.gone", b.EndedAt is null ? BadgeKind.Wait : BadgeKind.Gone); h.Text(" "); first = true; }     // the tag is a mark of its own: no dot after it
        // on a narrow screen the account stands here (the wide one has its column); its dot belongs to it, so none leads the line where it is not shown
        if (r.ShowAccount && r.Mark is { } account)
        {
            h.Open(Tag.Span); h.Class("day-sub-low"u8);
            if (!first) h.Text(" · ");
            account.InLine().Write(ref h);
            if (HasOwnText(r)) h.Text(" · ");
            h.Close(Tag.Span);
            first = true;
        }
        // a loan payment whose amount here is not the booking's says why, ahead of the purpose so it is not cut off
        if (b.Repaid is { } repaid) { Dot(ref h, ref first); h.T("booking.repaid", "principal", PlanText.Money(h, repaid, b.Currency)); }
        // a bank debit to PayPal named by what the PayPal payment paid for: the name above is that merchant's
        if (b.Names?.ViaProvider == true) { Dot(ref h, ref first); h.T("booking.via_provider"); }
        if (b.Counterparty.Length > 0 && b.PurposeShown.Length > 0)
        {
            // a card payment's record reads as "card payment" and its wallet; a purpose that repeats the name is left out (CounterpartyName.Purpose)
            var (card, wallet, text) = CounterpartyName.Purpose(b.PurposeShown, Name(b));
            if (card) { Dot(ref h, ref first); h.T("booking.card"); if (wallet is not null) { Dot(ref h, ref first); h.Text(wallet); } }
            else if (text.Length > 0) { Dot(ref h, ref first); h.Text(text); }
        }
        if (b.ShownDay is { } shownDay) { Dot(ref h, ref first); h.Text(shownDay.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture)); }
        if (b.IsIgnored) { Dot(ref h, ref first); h.T("booking.ignored"); }
        if (b.IsTransfer) { Dot(ref h, ref first); h.T("booking.transfer"); }
        if (b.HasLines) { Dot(ref h, ref first); h.T("booking.split"); }
        if (b.RefundOfId is not null) { Dot(ref h, ref first); h.T("booking.refund"); }
        if (b.IsManual) { Dot(ref h, ref first); h.T("booking.by_hand"); }
        if (b.CollectionIds.Count > 0) { Dot(ref h, ref first); h.Plural("booking.in_collections", b.CollectionIds.Count); }
    }

    /// <summary>The account the row shows (null for none): of a booking when the list shows accounts, of what is expected only when it has one.</summary>
    private static string? AccountOf(BRow r) => r.ShowAccount && (r.Plan is null || r.Plan.AccountId is not null) ? r.B.Names?.Account : null;

    /// <summary>Whether the line under the title holds something before the category (so the category needs its dot).</summary>
    private static bool SubHasText(BRow r) => r.Plan is not null || r.B.Status == "pending" || (r.ShowAccount && r.Mark is not null) || HasOwnText(r);

    /// <summary>Whether the line holds words of the booking itself, after its mark and account.</summary>
    private static bool HasOwnText(BRow r)
    {
        var b = r.B;
        if (b.Names?.ViaProvider == true) return true;
        if (b.Counterparty.Length > 0 && b.PurposeShown.Length > 0)
        {
            var (card, _, text) = CounterpartyName.Purpose(b.PurposeShown, Name(b));
            if (card || text.Length > 0) return true;
        }
        return b.Repaid is not null || b.ShownDay is not null || b.IsIgnored || b.IsTransfer || b.HasLines || b.RefundOfId is not null || b.IsManual || b.CollectionIds.Count > 0;
    }

    /// <summary>The category in the line under the title; a wide screen has a column of its own and hides this copy.</summary>
    private static void SubCategory(ref Html h, BRow r)
    {
        if (Linked(r.B) || r.B.Names?.Category is not { } category) return;
        if (SubHasText(r)) h.Text(" · ");
        h.Text(category);
    }

    private static void CategoryCell(ref Html h, BRow r)
    {
        if (Linked(r.B) || r.B.Names?.Category is not { } category) return;
        var b = r.B;
        if (b.Names.CategoryColor is { } color) Badge.CategoryText(ref h, category, color, b.CategorySource is "rule" or "learned" or "catalog" or "contract");
        else Badge.Text(ref h, category, "");
    }


    private static void AccountCell(ref Html h, BRow r)
    {
        if (Linked(r.B) || AccountOf(r) is not { } account) return;
        if (r.Mark is { } mark) mark.Write(ref h); else new QuietMark(account).Write(ref h);
    }

    /// <summary>A booking that is one leg of a linked transfer, with the other leg's account known. A debit named by what a provider's payment paid for keeps that name.</summary>
    public static bool Linked(BookingDto b) => b.IsTransfer && b.Names is { Partner: not null, ViaProvider: false };

    /// <summary>
    /// In a list over all accounts a linked transfer is one line: the leg where the money arrives is folded away, but only when both are in the result: the list is not narrowed at all, or it holds the other leg too.
    /// A filter that fits one leg only (a category, a merchant, an account, days) shows that leg.
    /// </summary>
    public static bool Doubled(BookingDto b, BookingsQuery q, IReadOnlySet<Guid> shown) => b.IsTransfer && b.Names?.PartnerId is { } other && b.Value > 0 && Both(q, shown, other);

    private static bool Both(BookingsQuery q, IReadOnlySet<Guid> shown, Guid other) => shown.Contains(other) || q is
    {
        AccountId: null, AccountIds: null, Q: null or "", Direction: null, Min: null, Max: null, From: null, To: null, CategoryIds: null, MerchantId: null, CollectionId: null, ContractId: null,
        Unconfirmed: false, Uncategorised: false, Counted: false, NotSavings: false, WithContract: false,
    };

    /// <summary>The other booking a line stands for alone: the leaving leg of a grey line whose arriving leg is folded away.</summary>
    public static Guid? PairOf(BRow r, BookingsQuery q, IReadOnlySet<Guid> shown) => r.ShowAccount && Linked(r.B) && r.B.Value < 0 && r.B.Names!.PartnerId is { } other && Both(q, shown, other) ? other : null;

    /// <summary>The rows with their accounts' signs; the column of the account stands only where more than one account can be in the list.</summary>
    public static BRow WithAccount(BRow row, BookingsView view, Finance.Banks.BankPictures pictures) =>
        view.Faces.Count < 2 ? row with { ShowAccount = false }
        : view.Faces.TryGetValue(row.B.AccountId, out var face) ? row with { Mark = new AccountMark(face, pictures) { Named = true } } : row;

    private static void Dot(ref Html h, ref bool first)
    {
        if (!first) h.Text(" · ");
        first = false;
    }

    private static void Amount(ref Html h, BRow r)
    {
        // between own accounts nothing comes in and nothing goes out: neutral, and over several accounts without a sign
        if (Linked(r.B)) Base.Ui.Money.Write(ref h, MoneyText.Shown(ref h, r.ShowAccount ? Math.Abs(r.B.Value) : r.B.Value, r.B.Currency), Base.Ui.MoneyTone.Zero);
        else MoneyText.Write(ref h, r.B.Value, r.B.Currency, plusSign: true);
    }

    /// <summary>The mark of a booking, for a list or the page of one booking; <paramref name="square"/> as the drafts draw it: a squared plate, and a tag on blue where no category is known.</summary>
    public static void Lead(ref Html h, BookingDto b, bool square = false, AvatarSize size = AvatarSize.Row)
    {
        // an expected payment wears the sign of its category like a booked one; without one, the clock
        if (b.Status == "expected" && b.Names?.Category is null) { PlanText.Mark(ref h, b.Counterparty, b.Id, "clock", size); return; }
        var n = b.Names;
        var name = b.Counterparty.Length > 0 ? Name(b) : b.PurposeShown;
        if (Linked(b)) { new Avatar(name) { IconName = Sym.Arrows, Cat = 0, Square = square, Size = size }.Write(ref h); return; }
        var avatar = new Avatar(name)
        {
            Image = n?.Picture is { } v && b.MerchantId is { } m ? "/api/merchants/" + m + "/picture?v=" + v : null,
            IconName = n?.CategoryIcon is { } icon && IconSprite.Has(icon) ? icon : null,
            Cat = n?.CategoryColor ?? n?.MerchantColor, Size = size,
        };
        if (square)
            avatar = b.IsTransfer && avatar.IconName is null ? new Avatar(name) { IconName = Sym.Arrows, Cat = 0, Square = true, Size = size }
                : new Avatar(name) { Image = avatar.Image, IconName = avatar.IconName ?? Sym.Tag, Cat = avatar.IconName is null ? 0 : avatar.Cat, Square = true, Size = size };
        avatar.Write(ref h);
    }

    /// <summary>The choosing of rows: the check box of every row posts its id in the body of the one form of the list (<c>form=</c> names it, so rows that script adds later belong to it too) and the buttons are the actions of Buchungen.</summary>
    public static TableSelection<BRow> Selection(string back) =>
        new("/bookings/bulk?back=" + Uri.EscapeDataString(back), "ids", static (ref Html h, BRow r) => h.Set(Attr.Value, r.Pair is { } other ? r.B.Id.ToString("D") + "," + other.ToString("D") : r.B.Id.ToString("D")),
            new BulkAction("bulk.category", "category", Ic.Bookmark), new BulkAction("bulk.confirm", "confirm_category", Ic.Check), new BulkAction("bulk.collection", "collection", Ic.Bookmark),
            new BulkAction("bulk.note", "note", Ic.Edit), new BulkAction("bulk.ignore", "ignore", Sym.EyeOff), new BulkAction("bulk.unignore", "unignore", Ic.Eye), new BulkAction("bulk.delete", "delete", Ic.Trash, ButtonKind.QuietDanger));

    private static void EndOfDay(ref Html h, BRow first, string? words = null)
    {
        if (first.Today) { h.Open(Tag.Span); h.Set(Attr.Id, "today"); h.Close(Tag.Span); }
        var incomplete = first.Warn ? h.Plain("bookings.incomplete") : null;
        if (first.Expected is { Amount: { } expected } coming)
        {
            // a day that is still to come: what the balance is expected to be at its end, as a sentence (never the figure alone, so it cannot be read as measured)
            new Base.Ui.DayEndAmount((words ?? h.Plain("bookings.expected_balance")).Replace("{amount}", PlanText.Money(h, expected, first.Currency), StringComparison.Ordinal), Base.Ui.MoneyTone.Plain, true, coming.Complete ? null : incomplete).Write(ref h);
            return;
        }
        if (first.End is not { Amount: { } amount } end) return;
        new Base.Ui.DayEndAmount(MoneyText.Shown(ref h, amount, first.Currency), MoneyText.Tone(amount), false, end.Complete ? null : incomplete).Write(ref h);
    }
}
