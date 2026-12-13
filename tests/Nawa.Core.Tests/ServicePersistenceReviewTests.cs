using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Nawa.Core.Contracts;
using Nawa.Core.Knowledge;
using Nawa.Core.Storage;
using Nawa.Core.Workspace;

namespace Nawa.Tests;

public sealed class ServicePersistenceReviewTests
{
    [Fact]
    public async Task EarlyDotNetIndexUpgradePreservesAlreadyIndexedContent()
    {
        await using var fixture = new KnowledgeFixture(scope =>
        {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(scope.Directory,"knowledge.sqlite3") }.ToString()); db.Open(); using var command = db.CreateCommand();
            command.CommandText = """
                CREATE TABLE indexed_files(path TEXT PRIMARY KEY,workspace_id TEXT NOT NULL,hash TEXT NOT NULL,profile TEXT NOT NULL,status TEXT NOT NULL,chunks INTEGER NOT NULL,error TEXT,updated_at TEXT NOT NULL);
                CREATE TABLE chunks(id TEXT PRIMARY KEY,path TEXT NOT NULL,workspace_id TEXT NOT NULL,position INTEGER NOT NULL,text TEXT NOT NULL,vector BLOB,profile TEXT NOT NULL);
                CREATE VIRTUAL TABLE chunks_fts USING fts5(id UNINDEXED,text, tokenize='unicode61');
                INSERT INTO indexed_files VALUES('/fixture/legacy.txt','legacy-workspace','hash','legacy:lexical','indexed',1,NULL,'2026-01-01T00:00:00Z');
                INSERT INTO chunks VALUES('legacy-chunk','/fixture/legacy.txt','legacy-workspace',0,'Preserved nebula content',NULL,'legacy:lexical');
                INSERT INTO chunks_fts VALUES('legacy-chunk','Preserved nebula content');
                """; command.ExecuteNonQuery();
        });
        // Migration preserves the saved snapshot, but a detached/unverifiable source is never current evidence.
        Assert.Empty(await fixture.Search("nebula","legacy-workspace"));
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(fixture.Scope.Directory,"knowledge.sqlite3") }.ToString()))
        {
            db.Open(); using var command = db.CreateCommand(); command.CommandText = "SELECT text FROM chunks WHERE id='legacy-chunk'";
            Assert.Equal("Preserved nebula content", command.ExecuteScalar());
        }
        await fixture.Knowledge.InvokeAsync("knowledge.remove",new() { ["workspaceId"] = "legacy-workspace" }); Assert.Empty(await fixture.Search("nebula","legacy-workspace"));
    }
    [Fact]
    public async Task OverlappingWorkspacesKeepIndependentSearchAndRemovalScopes()
    {
        await using var fixture = new KnowledgeFixture();
        var parent = Path.Combine(fixture.Scope.Directory,"project"); var child = Path.Combine(parent,"notes"); Directory.CreateDirectory(child);
        var file = Path.Combine(child,"shared.md"); await File.WriteAllTextAsync(file,"Orion planning notes shared by the parent and child workspaces.");
        var parentId = await fixture.AddWorkspace(parent); var childId = await fixture.AddWorkspace(child);
        await fixture.Index(childId); await fixture.Index(parentId);
        Assert.Single(await fixture.Search("Orion",parentId)); Assert.Single(await fixture.Search("Orion",childId));
        await fixture.Knowledge.InvokeAsync("knowledge.remove",new() { ["workspaceId"] = parentId });
        Assert.Empty(await fixture.Search("Orion",parentId)); Assert.Single(await fixture.Search("Orion",childId));
        await fixture.Index(parentId); File.Delete(file); await fixture.Index(childId);
        Assert.Empty(await fixture.Search("Orion",childId));
        // Removing one workspace's records preserves another workspace's snapshot, but deleted bytes are not current evidence.
        Assert.Empty(await fixture.Search("Orion",parentId));
        var parentStatus = (JsonArray)(await fixture.Knowledge.InvokeAsync("knowledge.status", new() { ["workspaceId"] = parentId }))!;
        Assert.Equal("unavailable", Assert.Single(parentStatus)!["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task MixedJapaneseAndEnglishQueriesDoNotLoseJapaneseSubstringMatches()
    {
        await using var fixture = new KnowledgeFixture();
        var root = Path.Combine(fixture.Scope.Directory,"multilingual"); Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root,"english.txt"),"Invoice number 42 has been paid.");
        await File.WriteAllTextAsync(Path.Combine(root,"japanese.txt"),"顧客管理の改善計画について担当者と相談します。");
        var id = await fixture.AddWorkspace(root); await fixture.Index(id);
        var matches = await fixture.Search("invoice 顧客管理",id);
        Assert.Equal(2,matches.Count);
        Assert.Contains(matches,x => x?["text"]?.GetValue<string>().Contains("顧客管理",StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task AFailedReindexDoesNotExposeOldTextAsCurrentKnowledge()
    {
        await using var fixture = new KnowledgeFixture();
        var root = Path.Combine(fixture.Scope.Directory,"revision"); Directory.CreateDirectory(root); var path = Path.Combine(root,"notes.txt");
        await File.WriteAllTextAsync(path,"Obsolete secret code nebula.");
        var id = await fixture.AddWorkspace(root); await fixture.Index(id); Assert.Single(await fixture.Search("nebula",id));
        await fixture.Settings.InvokeAsync("settings.update",new() { ["embeddingModelId"] = "fixture" });
        fixture.Knowledge.HostInvoke = (_,_,_) => throw new HttpRequestException("Embedding service unavailable");
        await File.WriteAllTextAsync(path,"Replacement content without the old secret."); await fixture.Index(id);
        await fixture.Settings.InvokeAsync("settings.update",new() { ["embeddingModelId"] = "" });
        Assert.Empty(await fixture.Search("nebula",id));
        var status = Assert.Single((JsonArray)(await fixture.Knowledge.InvokeAsync("knowledge.status",new()))!);
        Assert.Equal("failed",status!["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task ChangedEmbeddingProfilesCannotRankOldVectorsUntilReindex()
    {
        await using var fixture = new KnowledgeFixture(); var profile = "profile-a";
        fixture.Knowledge.HostInvoke = (method,args,_) =>
        {
            Assert.Equal("models.embed",method);
            return Task.FromResult<JsonNode?>(new JsonObject { ["profile"] = profile,["vectors"] = new JsonArray(args["input"]!.AsArray().Select(_ => (JsonNode?)new JsonArray(1,0,0)).ToArray()) });
        };
        await fixture.Settings.InvokeAsync("settings.update",new() { ["embeddingModelId"] = "fixture" });
        var root = Path.Combine(fixture.Scope.Directory,"vectors"); Directory.CreateDirectory(root); await File.WriteAllTextAsync(Path.Combine(root,"notes.txt"),"A topic found through semantic similarity.");
        var id = await fixture.AddWorkspace(root); await fixture.Index(id);
        Assert.Single(await fixture.Search("nonlexicalquery",id));
        profile = "profile-b"; Assert.Empty(await fixture.Search("nonlexicalquery",id));
        await fixture.Index(id); Assert.Single(await fixture.Search("nonlexicalquery",id));
    }

    [Fact]
    public void ChunkingMakesProgressAcrossSurrogatePairsAtSmallBoundaries()
    {
        var chunks = KnowledgeService.Chunk("🌙日本語🌟",1,0).Take(20).ToArray();
        Assert.Equal("🌙日本語🌟",string.Concat(chunks));
        Assert.All(chunks,chunk => Assert.False(char.IsLowSurrogate(chunk[0]) || char.IsHighSurrogate(chunk[^1])));
    }

    [Fact]
    public async Task LegacyImportHonorsSharedTombstonesIsIdempotentAndPreservesSource()
    {
        using var scope = new AgentTestScope(); _ = new ConversationStore(scope.Environment); var events = new NawaEventBus(); var settings = new SettingsService(scope.Environment,events);
        var original = Path.Combine(scope.Directory,"electron"); var shared = Path.Combine(original,"history","conversations.sqlite3"); var legacy = Path.Combine(original,"general-agent","chats.sqlite3");
        CreateAgentDatabase(shared,[new("shared-visible","Shared transcript",false),new("same-old-chat","Deleted in current app",true)]);
        CreateAgentDatabase(legacy,[new("same-old-chat","Stale legacy copy",false),new("legacy-only","Older transcript",false)]);
        await File.WriteAllTextAsync(Path.Combine(original,"app-settings.json"),"""{"language":"ar","theme":"dark","apiKey":"must-not-copy"}""");
        var beforeShared = SHA256.HashData(await File.ReadAllBytesAsync(shared)); var beforeLegacy = SHA256.HashData(await File.ReadAllBytesAsync(legacy));
        var migration = new LegacyMigrationService(scope.Environment,settings,events);
        var result = await migration.InvokeAsync("migration.import",new() { ["path"] = original }); Assert.Equal(2,result!["imported"]!.GetValue<int>());
        var copied = await new ConversationStore(scope.Environment).ListAsync(); Assert.Equal(2,copied.Count); Assert.DoesNotContain(copied,x => x?["metadata"]?["legacyId"]?.GetValue<string>() == "same-old-chat");
        var repeat = await migration.InvokeAsync("migration.import",new() { ["path"] = original }); Assert.Equal(0,repeat!["imported"]!.GetValue<int>()); Assert.Equal(2,repeat["skipped"]!.GetValue<int>());
        Assert.Equal(beforeShared,SHA256.HashData(await File.ReadAllBytesAsync(shared))); Assert.Equal(beforeLegacy,SHA256.HashData(await File.ReadAllBytesAsync(legacy)));
        var current = (JsonObject)(await settings.InvokeAsync("settings.get",new()))!; Assert.Equal("ar",current["language"]!.GetValue<string>()); Assert.False(current.ContainsKey("apiKey"));
        foreach(var chat in copied.OfType<JsonObject>())
        {
            var transcript = await new ConversationStore(scope.Environment).GetAsync(chat["id"]!.GetValue<string>());
            Assert.Equal(new[]{"user","assistant"},transcript!["messages"]!.AsArray().Select(x => x!["role"]!.GetValue<string>()));
            Assert.False(chat["metadata"]!["nativeContextResumable"]!.GetValue<bool>());
        }
    }

    [Fact]
    public async Task MalformedSecondLegacyDatabaseDoesNotPartiallyCommitFirstDatabase()
    {
        using var scope = new AgentTestScope(); var store = new ConversationStore(scope.Environment); var events = new NawaEventBus(); var settings = new SettingsService(scope.Environment,events);
        var original = Path.Combine(scope.Directory,"electron"); CreateAgentDatabase(Path.Combine(original,"history","conversations.sqlite3"),[new("first","First database",false)]);
        var invalid = Path.Combine(original,"general-agent","chats.sqlite3"); Directory.CreateDirectory(Path.GetDirectoryName(invalid)!);
        using(var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = invalid }.ToString())) { db.Open(); using var command = db.CreateCommand(); command.CommandText = "CREATE TABLE chats(id TEXT PRIMARY KEY,title TEXT); INSERT INTO chats VALUES('broken','Broken source'); CREATE TABLE entries(bad TEXT);"; command.ExecuteNonQuery(); }
        var migration = new LegacyMigrationService(scope.Environment,settings,events);
        await Assert.ThrowsAnyAsync<Exception>(() => migration.InvokeAsync("migration.import",new() { ["path"] = original }));
        Assert.Empty(await store.ListAsync());
    }

    private sealed record OldChat(string Id,string Title,bool Deleted);
    private static void CreateAgentDatabase(string path,IEnumerable<OldChat> chats)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString()); db.Open(); using var create = db.CreateCommand();
        create.CommandText = """
            CREATE TABLE chats(id TEXT PRIMARY KEY,title TEXT NOT NULL,cwd TEXT NOT NULL,modelId TEXT NOT NULL DEFAULT '',updatedAt INTEGER NOT NULL,running INTEGER NOT NULL DEFAULT 0,archivedAt INTEGER,trashedAt INTEGER,deletedAt INTEGER,cwdKey TEXT NOT NULL DEFAULT '');
            CREATE TABLE entries(seq INTEGER PRIMARY KEY,chatId TEXT NOT NULL REFERENCES chats(id),id TEXT NOT NULL UNIQUE,role TEXT NOT NULL,text TEXT NOT NULL,tool TEXT,activity TEXT,toolInput TEXT);
            """; create.ExecuteNonQuery();
        foreach(var chat in chats)
        {
            using var insert = db.CreateCommand(); insert.CommandText = "INSERT INTO chats(id,title,cwd,updatedAt,deletedAt) VALUES($id,$title,'C:\\work',1700000000000,$deleted)";
            insert.Parameters.AddWithValue("$id",chat.Id); insert.Parameters.AddWithValue("$title",chat.Title); insert.Parameters.AddWithValue("$deleted",chat.Deleted ? 1700000000001L : DBNull.Value); insert.ExecuteNonQuery();
            foreach(var role in new[]{"user","assistant"}) { using var entry = db.CreateCommand(); entry.CommandText = "INSERT INTO entries(chatId,id,role,text) VALUES($chat,$id,$role,$text)"; entry.Parameters.AddWithValue("$chat",chat.Id); entry.Parameters.AddWithValue("$id",chat.Id+"-"+role); entry.Parameters.AddWithValue("$role",role); entry.Parameters.AddWithValue("$text",role+" retained text"); entry.ExecuteNonQuery(); }
        }
    }

    private sealed class KnowledgeFixture : IAsyncDisposable
    {
        public AgentTestScope Scope { get; } = new();
        public NawaEventBus Events { get; } = new();
        public SettingsService Settings { get; }
        public WorkspaceService Workspace { get; }
        public KnowledgeService Knowledge { get; }
        public KnowledgeFixture(Action<AgentTestScope>? initialize = null) { initialize?.Invoke(Scope); Settings = new(Scope.Environment,Events); Workspace = new(Scope.Environment,Events); Knowledge = new(Scope.Environment,Workspace,Settings,Events); }
        public async Task<string> AddWorkspace(string path) => (await Workspace.InvokeAsync("workspaces.add",new() { ["path"] = path }))!["id"]!.GetValue<string>();
        public async Task Index(string id)
        {
            var finished = AgentsTests.WaitFor(Events,"knowledge.complete"); await Knowledge.InvokeAsync("knowledge.index",new() { ["workspaceId"] = id });
            Assert.Equal("completed",(await finished)["status"]!.GetValue<string>());
        }
        public async Task<JsonArray> Search(string query,string id) => (JsonArray)(await Knowledge.InvokeAsync("knowledge.search",new() { ["query"] = query,["workspaceId"] = id }))!;
        public async ValueTask DisposeAsync() { await Knowledge.DisposeAsync(); Scope.Dispose(); }
    }
    private sealed class UnusedNativeHost : INativeHost
    {
        public Task<JsonNode?> InvokeAsync(string operation,JsonObject args,CancellationToken ct = default) => throw new InvalidOperationException("Plain-text knowledge tests must not call the document host.");
    }
}
