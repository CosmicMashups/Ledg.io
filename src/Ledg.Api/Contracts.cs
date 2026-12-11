// What the API answers, for the generated web client. The endpoints build their answers as before;
// the tests hold every answer against these shapes.
namespace Ledg.Api.Contracts;

public sealed record Created(Guid Id);
public sealed record Me(Guid Id, bool IsAdmin, MeEntity[] Entities);
public sealed record MeEntity(Guid LegalEntityId, string[] Roles);
public sealed record AlarmNotice(string Key, string Text);
public sealed record PostResult(long Result);
public sealed record ReverseResult(Guid Result);
public sealed record NoResult(object? Result);
public sealed record Digest(long LedgerSeq, string? LedgerHash, long AuditSeq, string AuditHash);
public sealed record CloseResult(Digest Digest);

public sealed record JournalList(long Total, int Page, int PageSize, JournalRow[] Journals);
public sealed record JournalRow(Guid Id, string Status, DateOnly AccountingDate, long? JournalNumber, string? Description, string? SourceSystem,
    string? SourceId, Guid? ReversesJournalId, Guid? CorrectsJournalId, string? CreatedByEmail, bool Reversed, decimal Amount);
public sealed record Journal(Guid Id, string Status, int Version, DateOnly AccountingDate, string? Description, long? JournalNumber,
    string? SourceSystem, string? SourceId, string? EventType, Guid? ReversesJournalId, Guid? CorrectsJournalId, string? CreatedBy,
    DateTime? PostedAt, JournalLine[] Lines, JournalReference[] References, Attachment[] Attachments);
public sealed record JournalLine(int LineNo, Guid AccountId, string? Currency, decimal Debit, decimal Credit, decimal Rate,
    decimal FuncDebit, decimal FuncCredit, bool IsRounding);
public sealed record JournalReference(string System, string Id, string Label);
public sealed record Attachment(Guid Id, string FileName, string ContentType, long Size, string Sha256, string Status, string? UploadedBy, DateTime? AttachedAt);
public sealed record Preflight(Fault[] Faults);
public sealed record Fault(string Code, string Message);
public sealed record Correction(Guid ReversalId, Guid DraftId);
public sealed record Verification(string Ledger, string Audit, string Documents);

public sealed record Entity(Guid Id, string LegalName, string? TradeName, string FunctionalCurrency, bool MakerChecker,
    string? RegisteredAddress, string? Tin);
public sealed record Account(Guid Id, string Code, string Name, string AccountType, string NormalBalance, bool IsContra, Guid? ParentId, bool IsActive, string? Description);
public sealed record ImportDone(int Accounts, bool Preview);
public sealed record ImportFailed(ImportError[] Errors);
public sealed record Period(Guid Id, int FiscalYear, DateOnly StartDate, DateOnly EndDate, string Status);
public sealed record User(Guid Id, string Subject, string? Email, bool IsAdmin, bool IsDisabled);
public sealed record Member(Guid UserId, string? Email, string Role);

public sealed record UploadUrl(string Url);
public sealed record DownloadUrl(string Url, int ExpiresInSeconds);
public sealed record AttachmentState(Guid Id, string Status);

public sealed record TrialBalance(long AsOf, Guid PeriodId, DateOnly From, DateOnly To, string Currency, decimal UnclosedEarnings,
    TrialBalanceRow[] Rows, Dictionary<string, decimal> TotalsByType, TrialBalanceTotals Totals);
public sealed record TrialBalanceRow(Guid AccountId, string Code, string Name, string AccountType, decimal OpeningBalance, decimal Debit,
    decimal Credit, decimal ClosingBalance);
public sealed record TrialBalanceTotals(decimal OpeningBalance, decimal Debit, decimal Credit, decimal ClosingBalance);
public sealed record GeneralLedger(long AsOf, Guid AccountId, string Code, string Name, DateOnly From, DateOnly To, string Currency,
    decimal OpeningBalance, decimal Debit, decimal Credit, decimal ClosingBalance, long Total, int Page, int PageSize, GeneralLedgerRow[] Rows);
public sealed record GeneralLedgerRow(Guid JournalId, long JournalNumber, DateOnly Date, string? Description, int LineNo, string? SourceSystem,
    string? SourceId, decimal Debit, decimal Credit, decimal Balance);
public sealed record ChangesSinceClose(long AsOf, PeriodCloseMark? LastClose, long Total, int Page, int PageSize, ChangedJournal[] Journals);
public sealed record PeriodCloseMark(long Id, Guid PeriodId, DateTime ClosedAt, long AsOf);
public sealed record ChangedJournal(Guid JournalId, long JournalNumber, DateOnly Date, DateTime PostedAt, string? Description,
    Guid? ReversesJournalId, decimal Amount);

public sealed record CompanyProfile(DateOnly On, SettingDefinition[] Definitions, ProfileEntry[] Entries, FigureEntry[] Figures, Location[] Locations,
    DateOnly? RegisteredOn, DateOnly? OperationsBeganOn, DateOnly? ClosedOn, string[] Warnings);
public sealed record ProfileEntry(Guid Id, string Setting, DateOnly EffectiveFrom, string Value, string? Note, string? SavedBy, DateTime SavedAt,
    DateTime? WithdrawnAt, string? WithdrawReason, bool InForce);
public sealed record FigureEntry(Guid Id, int FiscalYear, decimal? TotalAssets, decimal? TotalLiabilities, decimal? LandAmount, decimal? GrossSales,
    decimal? NetTaxableIncome, bool IsFinal, string? Note, DateTime SavedAt, DateTime? WithdrawnAt, string? WithdrawReason, bool InForce);
public sealed record Location(Guid Id, string Name, string City, bool IsHeadOffice, DateOnly? OpenedOn, DateOnly? ClosedOn);
public sealed record SettingOption(string Value, string Label);
/// <param name="Kind">"choice", "text" or "count".</param>
public sealed record SettingDefinition(string Key, string Group, string Label, string Kind, SettingOption[] Options);
