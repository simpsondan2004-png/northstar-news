using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Northstar.Api.Data;
using Northstar.Api.Geo;
using Northstar.Api.Stories;
using Npgsql;

namespace Northstar.Api.Endpoints;

public static class MeEndpoints
{
    public const int MaxSaved = 500;
    public const int MaxFollows = 100;

    public static IEndpointRouteBuilder MapMeEndpoints(this IEndpointRouteBuilder app)
    {
        var me = app.MapGroup("/api/me").RequireAuthorization();

        me.MapGet("", async (ClaimsPrincipal principal, UserManager<ApplicationUser> users) =>
            await users.GetUserAsync(principal) is { } u ? Results.Ok(ToDto(u)) : Results.Unauthorized());

        // Only an explicitly present "displayName" property changes the name; null/"" clears it, absence leaves it alone.
        me.MapPatch("", async (JsonElement body, ClaimsPrincipal principal, UserManager<ApplicationUser> users) =>
        {
            if (await users.GetUserAsync(principal) is not { } u) return Results.Unauthorized();
            if (body.ValueKind != JsonValueKind.Object) return Results.Problem(statusCode: 400, title: "Expected a JSON object");
            var prop = body.EnumerateObject().Where(p => string.Equals(p.Name, "displayName", StringComparison.OrdinalIgnoreCase))
                .Select(p => (JsonElement?)p.Value).FirstOrDefault();
            if (prop is null) return Results.Ok(ToDto(u));
            string? name;
            switch (prop.Value.ValueKind)
            {
                case JsonValueKind.Null: name = null; break;
                case JsonValueKind.String:
                    if (!TryNormalizeDisplayName(prop.Value.GetString()!, out name, out var error))
                        return Results.Problem(statusCode: 400, title: error);
                    break;
                default: return Results.Problem(statusCode: 400, title: "displayName must be a string or null");
            }
            u.DisplayName = name;
            var r = await users.UpdateAsync(u);
            return r.Succeeded ? Results.Ok(ToDto(u)) : Results.Problem(statusCode: 400, title: "Update failed");
        });

        me.MapPost("/sessions/revoke-all", async (ClaimsPrincipal principal, UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn) =>
        {
            if (await users.GetUserAsync(principal) is not { } u) return Results.Unauthorized();
            // Cookies stop validating within Auth:SecurityStampValidationMinutes; bearer access tokens expire within 15 minutes
            // and cannot be refreshed any more.
            await users.UpdateSecurityStampAsync(u);
            await signIn.SignOutAsync();
            return Results.NoContent();
        });

        me.MapDelete("", async ([Microsoft.AspNetCore.Mvc.FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] DeleteMeRequest? body, ClaimsPrincipal principal, UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn) =>
        {
            if (string.IsNullOrEmpty(body?.Password)) return Results.Problem(statusCode: 400, title: "password is required");
            if (await users.GetUserAsync(principal) is not { } u) return Results.Unauthorized();
            var pw = await signIn.CheckPasswordSignInAsync(u, body.Password, lockoutOnFailure: true);
            if (!pw.Succeeded) return Results.Problem(statusCode: 403, title: "Wrong password");
            await users.UpdateSecurityStampAsync(u); // invalidate other sessions even if the delete below were to fail
            var r = await users.DeleteAsync(u); // saved_stories / followed_places cascade in the database
            if (!r.Succeeded) return Results.Problem(statusCode: 500, title: "Could not delete account");
            await signIn.SignOutAsync();
            return Results.NoContent();
        });

        me.MapGet("/saved", async (ClaimsPrincipal principal, UserManager<ApplicationUser> users, StoryQueries queries, CancellationToken ct) =>
            Results.Ok(await queries.SavedAsync(users.GetUserId(principal)!, ct)));

        me.MapPut("/saved/{storyId}", async (string storyId, ClaimsPrincipal principal, UserManager<ApplicationUser> users,
            NorthstarDbContext db, StoryQueries queries, TimeProvider time, CancellationToken ct) =>
        {
            if (!StoryId.IsValid(storyId)) return Results.Problem(statusCode: 400, title: "Invalid story id");
            var userId = users.GetUserId(principal)!;
            var title = await queries.LeadTitleAsync(storyId, ct);
            if (title is null) return Results.Problem(statusCode: 404, title: "Story not found");
            // Serialise this user's cap check + insert so concurrent PUTs cannot overshoot MaxSaved.
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({AdvisoryLocks.UserCapNamespace}, hashtext({userId}))", ct);
            if (await db.SavedStories.AnyAsync(s => s.UserId == userId && s.StoryId == storyId, ct))
                return Results.NoContent();
            if (await db.SavedStories.CountAsync(s => s.UserId == userId, ct) >= MaxSaved)
                return Results.Problem(statusCode: 409, title: $"Saved stories are limited to {MaxSaved}");
            db.SavedStories.Add(new SavedStory { UserId = userId, StoryId = storyId, TitleAtSave = title, SavedAt = time.GetUtcNow() });
            try
            {
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateException ex) when (IsViolation(ex, PostgresErrorCodes.UniqueViolation)) { /* identical PUT won the race: idempotent */ }
            catch (DbUpdateException ex) when (IsViolation(ex, PostgresErrorCodes.ForeignKeyViolation))
            {
                return Results.Unauthorized(); // the user row is gone (account deleted concurrently)
            }
            return Results.NoContent();
        });

        me.MapDelete("/saved/{storyId}", async (string storyId, ClaimsPrincipal principal, UserManager<ApplicationUser> users,
            NorthstarDbContext db, CancellationToken ct) =>
        {
            if (!StoryId.IsValid(storyId)) return Results.Problem(statusCode: 400, title: "Invalid story id");
            var userId = users.GetUserId(principal)!;
            await db.SavedStories.Where(s => s.UserId == userId && s.StoryId == storyId).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });

        me.MapGet("/follows", async (ClaimsPrincipal principal, UserManager<ApplicationUser> users,
            NorthstarDbContext db, GeoCache geo, CancellationToken ct) =>
        {
            var userId = users.GetUserId(principal)!;
            var codes = await db.FollowedPlaces.AsNoTracking().Where(f => f.UserId == userId).Select(f => f.M49Code).ToListAsync(ct);
            var snap = await geo.GetAsync(db, ct);
            var list = codes.Select(snap.Get).OfType<GeoNode>()
                .OrderBy(n => n.Name, StringComparer.InvariantCulture)
                .Select(n => new FollowDto(n.Code, n.Name, n.IsCountry,
                    snap.Chain(n.Code).Select(c => new GeoRef(c.Code, c.Name)).ToList()))
                .ToList();
            return Results.Ok(list);
        });

        me.MapPut("/follows/{code:int}", async (int code, ClaimsPrincipal principal, UserManager<ApplicationUser> users,
            NorthstarDbContext db, GeoCache geo, CancellationToken ct) =>
        {
            var userId = users.GetUserId(principal)!;
            if (!(await geo.GetAsync(db, ct)).Contains(code)) return Results.Problem(statusCode: 404, title: "Unknown geo code");
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({AdvisoryLocks.UserCapNamespace}, hashtext({userId}))", ct);
            if (await db.FollowedPlaces.AnyAsync(f => f.UserId == userId && f.M49Code == code, ct)) return Results.NoContent();
            if (await db.FollowedPlaces.CountAsync(f => f.UserId == userId, ct) >= MaxFollows)
                return Results.Problem(statusCode: 409, title: $"Followed places are limited to {MaxFollows}");
            db.FollowedPlaces.Add(new FollowedPlace { UserId = userId, M49Code = code });
            try
            {
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateException ex) when (IsViolation(ex, PostgresErrorCodes.UniqueViolation)) { /* identical PUT won the race: idempotent */ }
            catch (DbUpdateException ex) when (IsViolation(ex, PostgresErrorCodes.ForeignKeyViolation))
            {
                // Either the user or the geo area vanished between the checks and the insert.
                return ex.InnerException is PostgresException { ConstraintName: { } c } && c.Contains("user", StringComparison.OrdinalIgnoreCase)
                    ? Results.Unauthorized()
                    : Results.Problem(statusCode: 404, title: "Unknown geo code");
            }
            return Results.NoContent();
        });

        me.MapDelete("/follows/{code:int}", async (int code, ClaimsPrincipal principal, UserManager<ApplicationUser> users,
            NorthstarDbContext db, CancellationToken ct) =>
        {
            var userId = users.GetUserId(principal)!;
            await db.FollowedPlaces.Where(f => f.UserId == userId && f.M49Code == code).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });

        me.MapGet("/feed", async (string? limit, ClaimsPrincipal principal, UserManager<ApplicationUser> users,
            StoryQueries queries, CancellationToken ct) =>
        {
            if (!StoryEndpoints.TryParseLimit(limit, out var n))
                return Results.Problem(statusCode: 400, title: "Invalid limit");
            return Results.Ok(await queries.FollowedFeedAsync(users.GetUserId(principal)!, Math.Clamp(n, 1, 100), ct));
        });

        return app;
    }

    private static bool IsViolation(DbUpdateException ex, string sqlState) =>
        ex.InnerException is PostgresException pg && pg.SqlState == sqlState;

    /// <summary>NFC-normalises and trims; empty becomes null. Rejects control/format characters and over-long names.</summary>
    internal static bool TryNormalizeDisplayName(string raw, out string? name, out string error)
    {
        name = null; error = "";
        string normalized;
        try { normalized = raw.Normalize(System.Text.NormalizationForm.FormC).Trim(); }
        catch (ArgumentException) { error = "displayName is not valid Unicode"; return false; }
        if (normalized.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format))
        {
            error = "displayName must not contain control or formatting characters";
            return false;
        }
        if (normalized.Length > NorthstarDbContext.MaxDisplayNameLength)
        {
            error = $"displayName must be at most {NorthstarDbContext.MaxDisplayNameLength} characters";
            return false;
        }
        name = normalized.Length == 0 ? null : normalized;
        return true;
    }

    private static MeDto ToDto(ApplicationUser u) => new(u.Id, u.Email, u.DisplayName, u.CreatedAt, u.EmailConfirmed);
}
