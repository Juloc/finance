using Base.Core;
using Base.Ui;
using Base.Web.Files;
using Finance.Jobs;
using Finance.Services;

namespace Finance.Pages.Data;

/// <summary>
/// The file an export (or a tax export) made, sent as a download (<c>GET /settings/data/export/{id}/file</c>): a page that answers with <c>PageContext.File</c> (the base's file answer: <c>attachment</c>, <c>no-store</c>, <c>nosniff</c>, a sandboxing policy, 64 KiB pieces).
/// The job must be the person's own (another person's id is "not found", DATA-03). The file goes from the disk once it was sent whole: a copy that was aborted leaves it with its job (it still expires with the job), so a retry works.
/// </summary>
[Page("/settings/data/export/{id:guid}/file", FinanzenHost.Perm.Write)]
public sealed class ExportFilePage(JobRegistry jobs) : Page
{
    public override ValueTask Load(PageContext c)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        if (c.Caller is not { } caller || jobs.Find(caller.UserId, id)?.Result is not ExportDownload file) { c.Fail(Error.NotFound()); return ValueTask.CompletedTask; }
        var stream = new SentWholeStream(new FileStream(file.Path, new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.Read, Options = FileOptions.SequentialScan, BufferSize = 64 * 1024 }),
            () => jobs.Take<ExportDownload>(caller.UserId, id)?.Dispose());
        c.File(FileAnswer.Stream(stream, file.ContentType, file.Name, file.Bytes));
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) { }          // never shown: Load answers a file or a failure

    /// <summary>Reads a file and tells when it was closed after the last byte was read (a copy that was cut off does not).</summary>
    private sealed class SentWholeStream(Stream inner, Action sent) : Stream
    {
        private bool _end;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) { var n = inner.Read(buffer, offset, count); if (n == 0 && count > 0) _end = true; return n; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) { var n = await inner.ReadAsync(buffer, ct); if (n == 0 && !buffer.IsEmpty) _end = true; return n; }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask DisposeAsync() { await inner.DisposeAsync(); if (_end) sent(); await base.DisposeAsync(); }
        protected override void Dispose(bool disposing) { if (disposing) { inner.Dispose(); if (_end) sent(); } base.Dispose(disposing); }
    }
}
