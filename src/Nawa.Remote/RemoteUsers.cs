using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace Nawa.Remote;

public sealed record RemoteUser(string Id, string Name, bool Administrator, bool Enabled, string Stamp);
public sealed record RemoteLogin(RemoteUser User, string SessionId, DateTimeOffset Expires);

public sealed class RemoteUsers
{
    private readonly string connection;
    private readonly PasswordHasher<string> passwords = new(Options.Create(new PasswordHasherOptions { IterationCount = 210_000 }));
    private readonly string dummyHash;
    public RemoteUsers(ServerOptions options)
    {
        options.Validate();
        connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(options.DataDirectory, "users.sqlite3"), ForeignKeys = true, DefaultTimeout = 15 }.ToString();
        dummyHash = passwords.HashPassword("missing", Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        using var database = Open(); using var command = database.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS users(id TEXT PRIMARY KEY,name TEXT NOT NULL,normalized TEXT UNIQUE NOT NULL,password TEXT NOT NULL,
              admin INTEGER NOT NULL,enabled INTEGER NOT NULL,stamp TEXT NOT NULL,failures INTEGER NOT NULL DEFAULT 0,locked_until INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS sessions(id_hash TEXT PRIMARY KEY,user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,stamp TEXT NOT NULL,expires INTEGER NOT NULL);
            """;
        command.ExecuteNonQuery();
    }
    private SqliteConnection Open() { var db = new SqliteConnection(connection); db.Open(); return db; }
    public async Task<RemoteUser> CreateAsync(string name, string password, bool administrator, CancellationToken ct = default)
    {
        name = name.Trim();
        if (!Regex.IsMatch(name, @"^[\p{L}\p{N}][\p{L}\p{N}._@+-]{2,79}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))) throw new ArgumentException("Use a 3–80 character account name with letters, digits, dots or @+-_.");
        ValidatePassword(password);
        var user = new RemoteUser(Guid.NewGuid().ToString("N"), name, administrator, true, Guid.NewGuid().ToString("N"));
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO users(id,name,normalized,password,admin,enabled,stamp) VALUES($id,$name,$normalized,$password,$admin,1,$stamp)";
        cmd.Parameters.AddWithValue("$id", user.Id); cmd.Parameters.AddWithValue("$name", name); cmd.Parameters.AddWithValue("$normalized", name.ToUpperInvariant());
        cmd.Parameters.AddWithValue("$password", passwords.HashPassword(user.Id, password)); cmd.Parameters.AddWithValue("$admin", administrator ? 1 : 0); cmd.Parameters.AddWithValue("$stamp", user.Stamp);
        try { await cmd.ExecuteNonQueryAsync(ct); } catch (SqliteException error) when (error.SqliteErrorCode == 19) { throw new ArgumentException("That account name is already used."); }
        return user;
    }
    public async Task<RemoteLogin?> LoginAsync(string name, string password, CancellationToken ct = default)
    {
        if (name.Length > 80 || password.Length > 1024) return null;
        using var db = Open(); using var tx = db.BeginTransaction(); using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "SELECT id,name,admin,enabled,stamp,password,locked_until FROM users WHERE normalized=$name"; cmd.Parameters.AddWithValue("$name", name.Trim().ToUpperInvariant());
        RemoteUser? user = null; string hash = dummyHash; long locked = 0;
        using (var reader = await cmd.ExecuteReaderAsync(ct)) if (await reader.ReadAsync(ct)) { user = Read(reader); hash = reader.GetString(5); locked = reader.GetInt64(6); }
        var verification = passwords.VerifyHashedPassword(user?.Id ?? "missing", hash, password);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (user is null || !user.Enabled || locked > now || verification == PasswordVerificationResult.Failed)
        {
            if (user is not null && locked <= now)
            {
                cmd.CommandText = "UPDATE users SET failures=failures+1,locked_until=CASE WHEN failures>=4 THEN $until ELSE 0 END WHERE id=$id";
                cmd.Parameters.AddWithValue("$until", now + 900); cmd.Parameters.AddWithValue("$id", user.Id); await cmd.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct); return null;
        }
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant(); var expires = DateTimeOffset.UtcNow.AddHours(8);
        cmd.CommandText = "UPDATE users SET failures=0,locked_until=0,password=$password WHERE id=$id"; cmd.Parameters.AddWithValue("$id", user.Id);
        cmd.Parameters.AddWithValue("$password", verification == PasswordVerificationResult.SuccessRehashNeeded ? passwords.HashPassword(user.Id, password) : hash); await cmd.ExecuteNonQueryAsync(ct);
        cmd.CommandText = "DELETE FROM sessions WHERE expires <= $now"; cmd.Parameters.AddWithValue("$now", now); await cmd.ExecuteNonQueryAsync(ct);
        cmd.CommandText = "INSERT INTO sessions(id_hash,user_id,stamp,expires) VALUES($token,$id,$stamp,$expires)";
        cmd.Parameters.AddWithValue("$token", Digest(token)); cmd.Parameters.AddWithValue("$stamp", user.Stamp); cmd.Parameters.AddWithValue("$expires", expires.ToUnixTimeSeconds()); await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct); return new(user, token, expires);
    }
    public async Task<RemoteUser?> ValidateAsync(ClaimsPrincipal principal, CancellationToken ct = default)
    {
        var id = principal.FindFirstValue(ClaimTypes.NameIdentifier); var session = principal.FindFirstValue("nawa-session");
        if (id is null || session is null || session.Length != 64) return null;
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT u.id,u.name,u.admin,u.enabled,u.stamp FROM users u JOIN sessions s ON s.user_id=u.id WHERE s.id_hash=$token AND u.id=$id AND u.enabled=1 AND s.stamp=u.stamp AND s.expires>$now";
        cmd.Parameters.AddWithValue("$token", Digest(session)); cmd.Parameters.AddWithValue("$id", id); cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        using var reader = await cmd.ExecuteReaderAsync(ct); return await reader.ReadAsync(ct) ? Read(reader) : null;
    }
    public async Task RevokeAsync(ClaimsPrincipal principal, CancellationToken ct = default)
    {
        var token = principal.FindFirstValue("nawa-session"); if (token is null) return;
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "DELETE FROM sessions WHERE id_hash=$id"; cmd.Parameters.AddWithValue("$id", Digest(token)); await cmd.ExecuteNonQueryAsync(ct);
    }
    public async Task SetEnabledAsync(string id, bool enabled, string actingUser, CancellationToken ct = default)
    {
        if (id == actingUser && !enabled) throw new ArgumentException("You cannot disable your own active administrator account.");
        using var db = Open(); using var tx = db.BeginTransaction(); using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "UPDATE users SET enabled=$enabled,stamp=$stamp,failures=0,locked_until=0 WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id); cmd.Parameters.AddWithValue("$enabled", enabled ? 1 : 0); cmd.Parameters.AddWithValue("$stamp", Guid.NewGuid().ToString("N"));
        if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw new KeyNotFoundException("Account not found.");
        cmd.CommandText = "DELETE FROM sessions WHERE user_id=$id"; await cmd.ExecuteNonQueryAsync(ct); await tx.CommitAsync(ct);
    }
    public async Task ResetPasswordAsync(string id, string password, CancellationToken ct = default)
    {
        ValidatePassword(password); using var db = Open(); using var tx = db.BeginTransaction(); using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "UPDATE users SET password=$password,stamp=$stamp,failures=0,locked_until=0 WHERE id=$id";
        cmd.Parameters.AddWithValue("$password", passwords.HashPassword(id, password)); cmd.Parameters.AddWithValue("$stamp", Guid.NewGuid().ToString("N")); cmd.Parameters.AddWithValue("$id", id);
        if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw new KeyNotFoundException("Account not found.");
        cmd.CommandText = "DELETE FROM sessions WHERE user_id=$id"; await cmd.ExecuteNonQueryAsync(ct); await tx.CommitAsync(ct);
    }
    public async Task<IReadOnlyList<RemoteUser>> ListAsync(CancellationToken ct = default)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT id,name,admin,enabled,stamp FROM users ORDER BY name";
        using var reader = await cmd.ExecuteReaderAsync(ct); var result = new List<RemoteUser>(); while (await reader.ReadAsync(ct)) result.Add(Read(reader)); return result;
    }
    public static ClaimsPrincipal Principal(RemoteLogin login) => new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, login.User.Id), new Claim(ClaimTypes.Name, login.User.Name), new Claim(ClaimTypes.Role, login.User.Administrator ? "Administrator" : "User"), new Claim("nawa-session", login.SessionId) }, "Nawa.Remote"));
    private static RemoteUser Read(SqliteDataReader reader) => new(reader.GetString(0), reader.GetString(1), reader.GetInt32(2) != 0, reader.GetInt32(3) != 0, reader.GetString(4));
    private static void ValidatePassword(string password) { if (password.Length is < 12 or > 1024 || password.Contains('\0')) throw new ArgumentException("Use a password with 12–1024 characters."); }
    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
