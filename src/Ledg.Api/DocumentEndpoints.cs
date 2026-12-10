using System.Security.Cryptography;
using Ledg.Api.Auth;
using Npgsql;

namespace Ledg.Api;

public sealed record AttachmentInput(string? FileName, string? ContentType, long Size, string? Sha256);

/// <summary>
/// Documents on journals. The client declares a file, uploads it straight to storage with a signed URL, then asks for
/// it to be checked. Storage is never called inside a database transaction.
/// </summary>
public static class DocumentEndpoints
{
    private const int DownloadSeconds = 60;

    private static readonly string[] Types =
    [
        "application/pdf", "image/jpeg", "image/png", "image/webp", "text/csv", "text/plain",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
    ];

    public static void MapDocuments(this WebApplication app)
    {
        var entity = app.MapGroup("/api/entities/{entityId:guid}").RequireAuthorization();

        entity.MapPost("/journals/{id:guid}/attachments", (Guid entityId, Guid id, AttachmentInput body, HttpContext http, IConfiguration config, CancellationToken ct) =>
        {
            var max = config.GetValue("LEDG_MAX_DOCUMENT_BYTES", 20L * 1024 * 1024);   // PLACEHOLDER
            var name = body.FileName;
            if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || name.Any(c => char.IsControl(c) || c is '/' or '\\'))
                return Task.FromResult(Bad("fileName is required: at most 200 characters, without slashes or control characters."));
            if (!Types.Contains(body.ContentType)) return Task.FromResult(Bad("contentType must be one of: " + string.Join(", ", Types) + "."));
            if (body.Size <= 0 || body.Size > max) return Task.FromResult(Bad($"size must be between 1 and {max} bytes."));
            if (body.Sha256 is not { Length: 64 } hex || !hex.All(char.IsAsciiHexDigit))
                return Task.FromResult(Bad("sha256 must be 64 hexadecimal characters."));

            return LedgerEndpoints.Write(http, entityId, LedgerAction.Draft, "journal", id, async (c, tx) =>
            {
                await using var cmd = Db.Command(c, tx, "SELECT gl.add_attachment(@e, @j, @n, @t, @s, @h)",
                    ("e", entityId), ("j", id), ("n", name), ("t", body.ContentType), ("s", body.Size), ("h", Convert.FromHexString(hex)));
                return Results.Ok(new { id = (Guid)(await cmd.ExecuteScalarAsync(ct))! });
            }, requireKey: true);
        });

        entity.MapPost("/attachments/{id:guid}/upload-url", async (Guid entityId, Guid id, HttpContext http, CancellationToken ct) =>
        {
            var db = http.RequestServices.GetRequiredService<NpgsqlDataSource>();
            if (!await MayDraft(db, http, entityId, ct)) return Results.StatusCode(403);
            if (await Find(db, entityId, id, ct) is not { } file) return Results.NotFound();
            if (file.Attached) return Results.Problem("This document is already attached.", statusCode: 409, title: "already_attached");
            return await Storage(http, async store => Results.Ok(new { url = await store.SignUpload(file.Path, ct) }));
        });

        entity.MapPost("/attachments/{id:guid}/complete", async (Guid entityId, Guid id, HttpContext http, CancellationToken ct) =>
        {
            var db = http.RequestServices.GetRequiredService<NpgsqlDataSource>();
            if (!await MayDraft(db, http, entityId, ct)) return Results.StatusCode(403);
            if (await Find(db, entityId, id, ct) is not { } file) return Results.NotFound();
            var done = Results.Ok(new { id, status = "attached" });
            if (file.Attached) return done;

            return await Storage(http, async store =>
            {
                var fault = await Check(store, file, ct);
                if (fault == "not_uploaded") return Results.Problem("The file has not been uploaded.", statusCode: 409, title: fault);
                if (fault is not null)
                {
                    await store.Delete(file.Path, ct);   // an upload cannot overwrite, so clear the way for a retry
                    return Results.Problem("The uploaded file is not the one declared. Upload it again.", statusCode: 409, title: fault);
                }
                return await LedgerEndpoints.Write(http, entityId, LedgerAction.Draft, "attachment", id, async (c, tx) =>
                {
                    await using var cmd = Db.Command(c, tx, "SELECT gl.complete_attachment(@id)", ("id", id));
                    await cmd.ExecuteNonQueryAsync(ct);
                    return done;
                });
            });
        });

        entity.MapGet("/attachments/{id:guid}/download", async (Guid entityId, Guid id, HttpContext http, CancellationToken ct) =>
        {
            var db = http.RequestServices.GetRequiredService<NpgsqlDataSource>();
            if (await JournalEndpoints.Reader(db, http, entityId, ct) is null) return Results.StatusCode(403);
            if (await Find(db, entityId, id, ct) is not { } file) return Results.NotFound();
            if (!file.Attached) return Results.Problem("The file has not been uploaded.", statusCode: 409, title: "not_uploaded");
            return await Storage(http, async store => Results.Ok(new
            {
                url = await store.SignDownload(file.Path, file.Name, DownloadSeconds, ct),
                expiresInSeconds = DownloadSeconds,
            }));
        });

        entity.MapDelete("/attachments/{id:guid}", async (Guid entityId, Guid id, HttpContext http, CancellationToken ct) =>
        {
            string? path = null;
            var result = await LedgerEndpoints.Write(http, entityId, LedgerAction.Draft, "attachment", id, async (c, tx) =>
            {
                await using var cmd = Db.Command(c, tx, "SELECT gl.remove_attachment(@id)", ("id", id));
                path = (string)(await cmd.ExecuteScalarAsync(ct))!;
                return Results.Ok(new { id });
            });
            if (path is not null && result is IStatusCodeHttpResult { StatusCode: 200 }) await Discard(http, [path]);
            return result;
        });
    }

    /// <summary>Removes files whose records are already gone. A failure leaves an unreachable file, which is logged.</summary>
    internal static async Task Discard(HttpContext http, IReadOnlyList<string> paths)
    {
        if (http.RequestServices.GetService<IDocumentStore>() is not { } store) return;
        foreach (var path in paths)
        {
            try { await store.Delete(path, CancellationToken.None); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
                http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Ledg.Documents").LogWarning(e, "File {Path} was not removed", path);
            }
        }
    }

    /// <summary>'OK', or the first attached file that is missing from storage or no longer has its recorded hash.</summary>
    internal static Task<IResult> VerifyContent(HttpContext http, NpgsqlDataSource db, Guid entityId, Func<string, IResult> answer, CancellationToken ct)
        => Storage(http, async store =>
        {
            var rows = await Db.Query(db,
                "SELECT id, object_path, file_name, size_bytes, sha256 FROM gl.attachment WHERE legal_entity_id = @e AND status = 'attached' ORDER BY id",
                ct, ("e", entityId));
            foreach (var r in rows)
            {
                var file = new StoredFile((string)r["object_path"]!, (string)r["file_name"]!, (long)r["size_bytes"]!, (byte[])r["sha256"]!, true);
                if (await Check(store, file, ct) is { } fault)
                    return answer($"{(fault == "not_uploaded" ? "MISSING_OBJECT" : "CONTENT_MISMATCH")} (attachment {r["id"]})");
            }
            return answer("OK");
        });

    private sealed record StoredFile(string Path, string Name, long Size, byte[] Sha256, bool Attached);

    private static IResult Bad(string detail) => Results.Problem(detail, statusCode: 400);

    private static async Task<bool> MayDraft(NpgsqlDataSource db, HttpContext http, Guid entityId, CancellationToken ct)
        => await Permissions.FindAsync(db, http.User, ct) is { } user && Permissions.Can(user, entityId, LedgerAction.Draft);

    private static async Task<StoredFile?> Find(NpgsqlDataSource db, Guid entityId, Guid id, CancellationToken ct)
    {
        var rows = await Db.Query(db,
            "SELECT object_path, file_name, size_bytes, sha256, status FROM gl.attachment WHERE id = @id AND legal_entity_id = @e",
            ct, ("id", id), ("e", entityId));
        return rows.Count == 0 ? null : new StoredFile((string)rows[0]["object_path"]!, (string)rows[0]["file_name"]!,
            (long)rows[0]["size_bytes"]!, (byte[])rows[0]["sha256"]!, (string)rows[0]["status"]! == "attached");
    }

    /// <summary>Reads the stored file, never more than one byte past its declared size. Returns what is wrong, or null.</summary>
    private static async Task<string?> Check(IDocumentStore store, StoredFile file, CancellationToken ct)
    {
        await using var content = await store.Open(file.Path, ct);
        if (content is null) return "not_uploaded";
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var chunk = new byte[81_920];
        long size = 0;
        int read;
        while (size <= file.Size && (read = await content.ReadAsync(chunk, ct)) > 0)
        {
            hash.AppendData(chunk, 0, read);
            size += read;
        }
        if (size != file.Size) return "size_mismatch";
        return hash.GetHashAndReset().AsSpan().SequenceEqual(file.Sha256) ? null : "hash_mismatch";
    }

    private static async Task<IResult> Storage(HttpContext http, Func<IDocumentStore, Task<IResult>> work)
    {
        var unavailable = Results.Problem("Document storage is not available. Nothing was changed.", statusCode: 503, title: "storage_unavailable");
        if (http.RequestServices.GetService<IDocumentStore>() is not { } store) return unavailable;
        try { return await work(store); }
        catch (Exception e) when (e is HttpRequestException or IOException || e is TaskCanceledException && !http.RequestAborted.IsCancellationRequested)
        {
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Ledg.Documents").LogWarning(e, "Document storage failed");
            return unavailable;
        }
    }
}
