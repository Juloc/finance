using System.Text.Json.Nodes;

namespace Finance.Export;

/// <summary>How a column is written in the file (ARCHITECTURE 18.1): ids and text as strings, amounts as strings exactly as the database holds them, days as <c>YYYY-MM-DD</c>, times as UTC with microseconds and <c>Z</c>.</summary>
public enum ColType { Uuid, Text, Int, Bool, Num, Day, Time, Json }

/// <summary>One column of a kind. <see cref="Sql"/> is what is selected when it is not the column itself (a hash as hex); <see cref="Money"/> is an amount that is checked with its row's currency like every amount (<c>Money.Of</c>); <see cref="Missing"/> is what a file written before the column existed is read as (<see cref="MissingOf"/>: made from the rest of its line). <see cref="Parent"/> is the table the column points at (a pointer carries its owner, DATA-03); <see cref="Deferred"/> is set after the row exists, because its parent may come later in the file.</summary>
public sealed record Col(string Name, ColType Type, string? Parent = null, bool Deferred = false, string? Sql = null, bool Money = false, string? Missing = null, bool Optional = false, Func<System.Text.Json.JsonElement, string>? MissingOf = null);

/// <summary>A column that is left out of the file, with the code that says why (the page and the manifest name it).</summary>
public sealed record Left(string Table, string Column, string Code);

/// <summary>
/// One kind of row of the export (ARCHITECTURE 18.1, 18.2): <b>every column that is written is named here</b>, in the order of the file, so a new column cannot reach a file or be left out of it without
/// a line that says so (<c>ExportCoverageTests</c>). <see cref="Key"/> orders the rows and tells one from another; a kind whose key is <c>id</c> is told apart by it, the others by their whole key.
/// </summary>
/// <param name="RidesWith">The pointer that ties the rows to a booking or a savings goal: they are restored only for one that is new in this restore (a person's own lines, memberships and steps stay).</param>
/// <param name="Natural">What tells a row from another one of the same person besides its id (a category's key): a restore that finds it under another id uses that one, and compares the rest.</param>
/// <param name="Ignore">Columns a restore changes on the way in, which a comparison with what is there must not count as a difference.</param>
/// <param name="History">Written to <c>history/</c> as a record of what happened and never restored.</param>
public sealed record Kind(string Name, string Table, Col[] Cols, string[] Key, string? RidesWith = null, NaturalKey? Natural = null, string[]? Ignore = null, bool History = false, string? Order = null)
{
    public bool HasId => Key is ["id"];
    public string File => (History ? "history/" : "data/") + Name + ".ndjson";
    public int Index(string column) => Array.FindIndex(Cols, c => c.Name == column);
}

/// <summary>A second identity of a row: the SQL that makes it and the same value made from a line of the file (null: the row has none).</summary>
public sealed record NaturalKey(string Sql, Func<JsonObject, string?> Of);

/// <summary>
/// The list of what is exported and what is not (ARCHITECTURE 18.1, 18.2). Order matters: it is the order a restore needs, parents first.
/// </summary>
public static class ExportKinds
{
    private static Col U(string n, string? parent = null, bool deferred = false) => new(n, ColType.Uuid, parent, deferred);
    private static Col S(string n) => new(n, ColType.Text);
    /// <summary>A nullable column that a file from before it existed does not have: read as null.</summary>
    private static Col O(Col c) => c with { Optional = true };
    private static Col I(string n) => new(n, ColType.Int);
    private static Col B(string n) => new(n, ColType.Bool);
    private static Col N(string n) => new(n, ColType.Num);
    private static Col M(string n) => new(n, ColType.Num, Money: true);
    private static Col D(string n) => new(n, ColType.Day);
    private static Col T(string n) => new(n, ColType.Time);
    private static Col J(string n) => new(n, ColType.Json);

    private static readonly string[] Id = ["id"];

    private static string? Text(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public static readonly Kind Settings = new("settings", "user_settings", [S("key"), J("value"), T("updated_at")], ["key"]);

    public static readonly Kind Pictures = new("merchant_pictures", "merchant_pictures", [U("merchant_id", "merchants"), S("content_type"), new Col("sha256", ColType.Text, Sql: "encode(\"sha256\", 'hex')"), I("width"), I("height"), S("source"), S("source_host"), T("created_at")], ["merchant_id"]);

    public static readonly Kind Bookings = new("bookings", "bookings",
    [
        U("id"), U("account_id", "accounts"), S("key"), S("status"), D("booking_day"), D("value_day"), M("amount"), S("currency"), S("counterparty"), S("counterparty_norm"), S("purpose"), S("mcc"),
        S("note"), B("is_ignored"), U("transfer_id"), U("refund_of_id", "bookings", deferred: true), U("category_id", "categories"), S("category_source"), U("merchant_id", "merchants"), B("is_transfer"),
        S("transfer_source"), U("contract_id", "contracts"), S("contract_source"), O(new("merchant_source", ColType.Text)), O(new("category_by_guest", ColType.Bool, Sql: "(case when made_by is not null then true else category_by_guest end)::text")), O(new("shown_day", ColType.Day)), O(new("category_decided_on", ColType.Day)), O(new("shown_purpose", ColType.Text)), S("counter_iban_last4"), T("first_seen_at"), T("updated_at"), T("ended_at"), U("ended_by_id", "bookings", deferred: true),
    ], Id);

    /// <summary>The kinds a person owns, in the order a restore needs: a kind comes after every kind its pointers name.</summary>
    public static readonly IReadOnlyList<Kind> All =
    [
        Settings,
        new("account_groups", "account_groups", [U("id"), S("name"), I("sort"), B("is_default")], Id, Natural: new("case when is_default then 'default' end", o => o["is_default"]?.GetValue<bool>() == true ? "default" : null)),
        new("accounts", "accounts", [U("id"), U("group_id", "account_groups"), S("kind"), S("name"), S("institution"), S("currency"), S("iban_last4"), S("source"), B("is_active"), B("in_net_worth"),
            U("counts_as_id", "accounts", deferred: true), T("created_at"), T("updated_at"),
            new("in_sum", ColType.Bool, MissingOf: line => Finance.Accounts.AccountStore.StartsInSum(line.TryGetProperty("kind", out var k) && k.ValueKind == System.Text.Json.JsonValueKind.String ? k.GetString() : null) ? "true" : "false"), O(B("ai_hidden")),
            O(B("in_free")), new("in_forecast", ColType.Bool, Missing: "true"), new("in_spending", ColType.Bool, Missing: "true"), O(B("kind_set")), new("keep_iban", ColType.Bool, Missing: "false"), O(S("bic"))], Id, Ignore: ["source"]),
        new("balances", "balances", [U("id"), U("account_id", "accounts"), M("amount"), S("currency"), S("type"), S("source"), D("as_of"), S("note"), T("captured_at")], Id),
        new("category_seeds", "category_seeds", [T("seeded_at"), S("language")], ["language"]),
        new("categories", "categories", [U("id"), S("key"), U("parent_id", "categories", deferred: true), S("name"), I("color"), S("icon"), I("sort"), B("is_default"), T("archived_at"), T("created_at"), T("updated_at")], Id,
            Natural: new("key", o => Text(o, "key"))),
        new("merchants", "merchants", [U("id"), S("name"), S("name_norm"), I("color"), S("icon"), T("created_at"), T("updated_at")], Id, Natural: new("name_norm", o => Text(o, "name_norm"))),
        new("merchant_spellings", "merchant_spellings", [U("id"), U("merchant_id", "merchants"), S("spelling_norm"), T("created_at")], Id),
        new("merchant_dismissals", "merchant_dismissals", [U("merchant_id", "merchants"), S("spelling_norm")], ["merchant_id", "spelling_norm"]),
        Pictures,
        new("category_rules", "category_rules", [U("id"), S("origin"), I("priority"), B("is_enabled"), S("match_field"), S("match_mode"), S("pattern"), U("merchant_id", "merchants"), S("iban_last4"), S("direction"),
            N("min_amount"), N("max_amount"), S("mcc"), U("category_id", "categories"), B("mark_transfer"), B("stop"), T("created_at"), T("updated_at")], Id),
        new("transfer_rules", "transfer_rules", [U("id"), U("account_id", "accounts"), S("counterparty_norm"), S("direction"), U("target_account_id", "accounts"), T("updated_at"), O(new("answer", ColType.Text))], Id),
        new("collections", "collections", [U("id"), S("name"), S("name_norm"), S("note"), I("color"), S("icon"), D("starts_on"), D("ends_on"), S("status"), T("created_at"), T("updated_at")], Id,
            Natural: new("name_norm", o => Text(o, "name_norm"))),
        new("contracts", "contracts", [U("id"), S("direction"), S("name"), S("provider_key"), M("amount"), S("currency"), S("cycle"), I("interval"), D("anchor_on"), D("ends_on"), U("account_id", "accounts"),
            U("category_id", "categories"), B("is_active"), B("counts_as_fixed_cost"), B("auto_detected"), D("min_term_ends_on"), I("notice_value"), S("notice_unit"), B("auto_renews"), S("cancel_state"),
            D("cancel_sent_on"), D("cancel_confirmed_on"), S("customer_number"), S("contact"), S("note"), T("created_at"), T("updated_at"), S("match_text"), O(I("renew_months"))], Id),
        Bookings,
        new("booking_lines", "booking_lines", [U("id"), U("booking_id", "bookings"), N("amount"), S("note"), I("sort"), U("category_id", "categories")], Id, RidesWith: "booking_id"),
        new("booking_collections", "booking_collections", [U("collection_id", "collections"), U("booking_id", "bookings"), T("added_at")], ["collection_id", "booking_id"], RidesWith: "booking_id"),
        new("booking_ratings", "booking_ratings", [U("booking_id", "bookings"), S("rating"), T("created_at"), T("updated_at")], ["booking_id"], RidesWith: "booking_id"),
        new("booking_successors", "booking_successors", [U("old_id"), U("new_id", "bookings"), U("account_id", "accounts"), S("old_key"), T("at")], ["old_id"]),
        new("refund_dismissals", "refund_dismissals", [U("refund_id", "bookings"), U("original_id", "bookings")], ["refund_id", "original_id"]),
        new("transfer_dismissals", "transfer_dismissals", [U("a_booking_id", "bookings"), U("b_booking_id", "bookings"), T("dismissed_at")], ["a_booking_id", "b_booking_id"]),
        new("contract_price_changes", "contract_price_changes", [U("id"), U("contract_id", "contracts"), N("old_amount"), N("new_amount"), N("percent"), D("detected_on"), U("evidence_id", "bookings"), S("status"), T("created_at")], Id),
        new("contract_aliases", "contract_aliases", [U("contract_id", "contracts"), S("provider_key"), T("created_at")], ["contract_id", "provider_key"]),
        new("contract_changes", "contract_changes", [U("id"), U("contract_id", "contracts"), S("kind"), D("day"), N("old_amount"), N("new_amount"), U("old_account_id"), U("new_account_id"), D("old_ends_on"), S("alias_key"), J("booking_ids"), T("created_at"), T("undone_at")], Id),
        // version 5: what a person knows of tomorrow (14.13, 14.14)
        new("contract_changes_ahead", "contract_changes_ahead", [U("id"), U("contract_id", "contracts"), D("day"), N("amount"), U("account_id", "accounts"), T("created_at"), T("updated_at")], Id),
        new("planned_payments", "planned_payments", [U("id"), S("direction"), M("amount"), S("currency"), B("is_about"), D("planned_on"), D("planned_month"), S("name"), U("account_id", "accounts"), U("category_id", "categories"),
            U("contract_id", "contracts"), S("note"), S("state"), U("booking_id", "bookings"), S("met_source"), T("met_at"), T("created_at"), T("updated_at")], Id),
        // version 10: how money moves between the person's own accounts (14.17); a target comes back with its plan
        new("transfer_plans", "transfer_plans", [U("id"), S("name"), U("from_account_id", "accounts"), S("currency"), S("kind"), U("income_contract_id", "contracts"), I("delay_days"), I("day_of_month"), I("weekday"), D("once_on"),
            D("starts_on"), D("ends_on"), M("keep_amount"), B("is_active"), T("deleted_at"), T("created_at"), T("updated_at"),
            // version 12; a plan of an older file keeps no contracts
            new("keep_contracts", ColType.Bool, Missing: "false")], Id),
        new("transfer_plan_parts", "transfer_plan_parts", [U("plan_id", "transfer_plans"), I("sort"), U("to_account_id", "accounts"), S("currency"), S("kind"), N("amount"), N("percent")], ["plan_id", "sort"], RidesWith: "plan_id"),
        // version 6: what the statements of a credit card say beside their bookings (14.15); the instalment purchases are made from them again
        new("card_statements", "card_statements", [U("id"), U("account_id", "accounts"), D("starts_on"), D("ends_on"), S("currency"), M("owed_before"), M("owed_after"), D("debit_on"), M("debit_amount"), S("debit_last4"), T("read_at")], Id),
        new("card_statement_rows", "card_statement_rows", [U("statement_id", "card_statements"), I("sort"), S("kind"), S("merchant"), N("amount"), I("paid"), I("months"), D("day"), N("interest")], ["statement_id", "sort"]),
        new("contract_dismissals", "contract_dismissals", [S("provider_key"), S("currency"), new("amount", ColType.Num, Missing: "0"), T("dismissed_at"), new("answer", ColType.Text, Missing: "ignored")], ["provider_key", "currency", "amount"]),
        new("hint_answers", "hint_answers", [S("key"), S("answer"), T("answered_at")], ["key"]),
        new("budget_proposal_dismissals", "budget_proposal_dismissals", [U("category_id", "categories"), T("dismissed_at")], ["category_id"]),
        // version 2 (AI-4): what a person saves for (the AI tool switch is a base setting and travels with the settings)
        new("savings_goals", "savings_goals", [U("id"), S("name"), M("target"), S("currency"), M("saved"), D("due"), S("icon"), T("created_at"), T("updated_at")], Id),
        new("budgets", "budgets", [U("id"), S("name"), M("amount"), S("currency"), S("period"), D("anchor_on"), I("length_days"), D("starts_on"), D("ends_on"), S("carry"), S("carry_start"), D("carry_from"), B("is_active"),
            T("created_at"), T("updated_at"), O(M("carry_cap")), O(U("rest_goal_id", "savings_goals")), O(D("rest_since"))], Id),
        // version 7: which closed periods have given their rest to a goal, so a restore gives none twice
        new("budget_rests", "budget_rests", [U("budget_id", "budgets"), D("period_start"), U("goal_id", "savings_goals"), N("amount"), T("at")], ["budget_id", "period_start"]),
        new("budget_categories", "budget_categories", [U("budget_id", "budgets"), U("category_id", "categories"), B("include_children")], ["budget_id", "category_id"]),
        new("budget_accounts", "budget_accounts", [U("budget_id", "budgets"), U("account_id", "accounts")], ["budget_id", "account_id"]),
        new("budget_merchants", "budget_merchants", [U("budget_id", "budgets"), U("merchant_id", "merchants")], ["budget_id", "merchant_id"]),
        new("budget_collections", "budget_collections", [U("budget_id", "budgets"), U("collection_id", "collections")], ["budget_id", "collection_id"]),
        new("loans", "loans", [U("id"), S("name"), S("kind"), S("currency"), U("account_id", "accounts"), U("contract_id", "contracts"), B("in_net_worth"), N("interest_rate"), M("payment"), S("cycle"), I("interval"),
            D("first_payment_on"), D("ends_on"), M("fees"), B("is_active"), S("note"), T("created_at"), T("updated_at"), O(D("started_on")), O(M("original_amount"))], Id),
        new("loan_balances", "loan_balances", [U("id"), U("loan_id", "loans"), D("as_of"), N("amount"), S("note"), T("captured_at")], Id),
        new("assets", "assets", [U("id"), S("kind"), S("name"), S("currency"), N("share_percent"), B("in_net_worth"), D("acquired_on"), M("purchase_price"), J("facts"), S("note"), T("created_at"), T("updated_at")], Id),
        new("asset_valuations", "asset_valuations", [U("id"), U("asset_id", "assets"), N("amount"), D("valued_on"), T("recorded_at"), S("method"), S("note")], Id),
        new("asset_debts", "asset_debts", [U("asset_id", "assets"), U("loan_id", "loans"), N("allocation_percent"), S("relation")], ["asset_id", "loan_id"]),
        // version 9: which contracts belong to a property (15.13); 8 is the version of a branch that is not merged yet
        new("asset_contracts", "asset_contracts", [U("asset_id", "assets"), U("contract_id", "contracts"), T("created_at")], ["asset_id", "contract_id"]),
        new("securities", "securities", [U("id"), S("isin"), S("wkn"), S("name"), S("price_symbol"), D("symbol_checked_on"), S("price_error"), T("created_at")], Id,
            Natural: new("coalesce(isin, '~' || wkn)", o => Text(o, "isin") ?? (Text(o, "wkn") is { } w ? "~" + w : null))),
        new("security_prices", "security_prices", [U("security_id", "securities"), D("day"), S("source"), N("price"), S("currency")], ["security_id", "day", "source"]),
        new("depot_trades", "depot_trades", [U("id"), U("account_id", "accounts"), U("security_id", "securities"), S("type"), D("day"), N("quantity"), N("price"), M("amount"), M("fees"), M("taxes"), S("currency"),
            N("cost_price"), S("source"), U("booking_id", "bookings"), S("note"), T("created_at")], Id),
        new("depot_snapshots", "depot_snapshots", [U("id"), U("account_id", "accounts"), D("as_of"), T("captured_at")], Id),
        new("depot_snapshot_positions", "depot_snapshot_positions", [U("snapshot_id", "depot_snapshots"), U("security_id", "securities"), N("quantity"), N("price"), S("price_currency"), D("price_day"), N("market_value"),
            S("value_currency"), N("cost_price"), S("cost_currency")], ["snapshot_id", "security_id"]),
        new("depot_snapshot_unassigned", "depot_snapshot_unassigned", [U("id"), U("snapshot_id", "depot_snapshots"), S("name"), N("quantity"), N("market_value"), S("value_currency")], Id),
        new("depot_booking_dismissals", "depot_booking_dismissals", [U("booking_id", "bookings"), T("at")], ["booking_id"]),
        new("tax_candidates", "tax_candidates", [U("id"), I("tax_year"), U("booking_id", "bookings"), U("line_id", "booking_lines"), S("tax_code"), S("status"), N("eligible_percent"), S("source"), N("confidence"), S("reason"), S("rule_version"), S("note"),
            T("created_at"), T("updated_at"), T("reviewed_at")], Id),
        new("tax_mappings", "tax_mappings", [U("id"), S("match_kind"), U("merchant_id", "merchants"), S("counterparty_norm"), U("category_id", "categories"), S("action"), S("tax_code"), N("eligible_percent"), T("created_at")], Id),
        new("tax_settings", "tax_settings", [B("enabled"), B("auto_suggest"), T("updated_at")], ["updated_at"]),
        // version 3: the course of each goal; it comes back with a goal that is new in the restore
        new("savings_goal_steps", "savings_goal_steps", [U("id"), U("goal_id", "savings_goals"), T("at"), N("saved")], Id, RidesWith: "goal_id"),
        new("net_worth_parts", "net_worth_parts", [D("day"), S("kind"), U("account_id", "accounts"), U("asset_id", "assets"), U("loan_id", "loans"), S("currency"), M("amount"), T("captured_at")],
            ["day", "kind", "account_id", "asset_id", "loan_id", "currency"], Order: "\"day\", \"kind\", coalesce(\"account_id\", \"asset_id\", \"loan_id\"), \"currency\""),
    ];

    /// <summary>What happened, written as a record and never restored: a restore that wrote history would forge it (18.1).</summary>
    public static readonly IReadOnlyList<Kind> Histories =
    [
        new("import_runs", "import_runs", [U("id"), U("account_id"), S("format"), S("file_name"), S("state"), J("counts"), T("created_at"), T("applied_at")], Id, History: true),
        new("audit", "app_audit", [U("id"), T("at"), S("action"), new Col("subject", ColType.Uuid, Sql: "(case when \"action\" like 'share%' or \"action\" like '%shared%' then null else \"subject\" end)::text"), new Col("detail", ColType.Json, Sql: "((case when \"action\" like 'share.%' or \"action\" like '%shared%' then \"detail\" - 'account' else \"detail\" end) - 'by' - 'person' - 'owner')::text")], Id, History: true),
    ];

    public static IEnumerable<Kind> Everything => All.Concat(Histories);

    /// <summary>The codes <see cref="Excluded"/> gives and <c>notExported</c> of the manifest names; the page has a text for each (<c>export.not.&lt;code&gt;</c>).</summary>
    public const string Raw = "raw", IbanToken = "iban_token", Bank = "bank", Secret = "secret", Runs = "runs", ViewSetting = "view_setting", Shares = "shares", Account = "account", Derived = "derived",
        Pointer = "pointer", Person = "person", Legal = "legal", Undo = "undo";

    /// <summary>Columns of a table that is exported, left out with a reason. <c>ExportCoverageTests</c> fails for any column that is neither written nor named here.</summary>
    public static readonly IReadOnlyList<Left> Excluded =
    [
        new("accounts", "iban_token", IbanToken), new("accounts", "iban_sealed", IbanToken), new("bookings", "raw", Raw), new("bookings", "counter_iban_token", IbanToken), new("bookings", "day", Derived), new("bookings", "made_by", Person),
        new("category_rules", "iban_token", IbanToken), new("balances", "import_run_id", Runs), new("card_statements", "import_run_id", Runs), new("card_statements", "debit_token", IbanToken), new("depot_snapshots", "report_id", Bank),
        new("import_runs", "file_sha256", Runs), new("import_runs", "plan", Runs), new("import_runs", "plan_digest", Runs), new("import_runs", "upload_id", Runs), new("import_runs", "made_account", Runs),
    ];

    /// <summary>Columns that are written, but not in the kind's data file: the bytes of a picture are the file in <c>pictures/</c>.</summary>
    public static readonly IReadOnlyList<Left> Elsewhere = [new("merchant_pictures", "bytes", "pictures")];

    /// <summary>Whole tables that are not exported, with the reason (the bank's side, the installation's, other people's).</summary>
    public static readonly IReadOnlyList<Left> ExcludedTables =
    [
        new("bank_profiles", "*", Secret), new("bank_connections", "*", Bank), new("bank_accounts", "*", Bank), new("transfer_runs", "*", Runs), new("transfer_marks", "*", Runs), new("transfer_answer_rows", "*", Runs), new("transfer_since", "*", Runs), new("transfer_run_pairs", "*", Runs), new("bank_callbacks", "*", Bank), new("bank_sync_runs", "*", Bank), new("bank_raw_reports", "*", Raw), new("source_dumps", "*", Raw), new("booking_origins", "*", Runs),
        new("import_effects", "*", Runs), new("import_dropped", "*", Runs), new("category_fills", "*", Runs), new("category_fill_effects", "*", Runs), new("tidy_steps", "*", Undo), new("tidy_step_bookings", "*", Undo), new("tidy_offers", "*", "what the AI proposed; it can be asked again"), new("tidy_name_offers", "*", "what the AI proposed; it can be asked again"), new("tidy_name_steps", "*", Undo), new("import_sources", "*", IbanToken), new("account_ids", "*", IbanToken), new("hint_dismissals", "*", ViewSetting), new("account_shares", "*", Shares),
        new("users", "*", Account), new("sessions", "*", Account), new("recovery_codes", "*", Account), new("invites", "*", Account), new("account_audit", "*", Account), new("hub_flows", "*", Account), new("access_ended", "*", Account),
        new("contract_merges", "*", Undo), new("merges", "*", Undo), new("merge_journal", "*", Undo), new("hub_logout_tokens", "*", Account), new("fx_rates", "*", Derived), new("bank_pictures", "*", Derived), new("card_plans", "*", Derived), new("job_state", "*", Derived), new("notices_told", "*", Derived), new("legal_texts", "*", Legal),
    ];

    /// <summary>What the manifest's <c>notExported</c> lists: the distinct codes with what they cover, so a person can read what is not in the file.</summary>
    public static IEnumerable<(string Code, string[] What)> NotExported() =>
        Excluded.Concat(ExcludedTables).GroupBy(l => l.Code).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (g.Key, g.Select(l => l.Column == "*" ? l.Table : $"{l.Table}.{l.Column}").Order(StringComparer.Ordinal).ToArray()));
}
