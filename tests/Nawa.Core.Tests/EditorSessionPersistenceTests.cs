using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Nawa.Core.Storage;

namespace Nawa.Tests;

public sealed class EditorSessionPersistenceTests
{
    [Fact]
    public async Task ActiveVersionMirrorPreservesEveryInactiveVersionAndOpaqueProviderState()
    {
        using var scope = new AgentTestScope(); var store = new ConversationStore(scope.Environment); var conversation = await store.CreateAsync("Report.docx","file"); var id = conversation["id"]!.GetValue<string>();
        await store.UpdateAsync(id,new() { ["metadata"] = new JsonObject { ["filePath"] = "C:\\Documents\\Report.docx" } });
        var state = Session(); Assert.Equal(1,await store.SaveEditorSessionAsync(id,0,state));
        var loaded = await store.LoadEditorSessionAsync(id); Assert.True(JsonNode.DeepEquals(state,loaded!["state"]));
        var visible = (await store.GetAsync(id))!; var messages = visible["messages"]!.AsArray();
        Assert.Equal(new[]{"revised question","revised answer"},messages.Select(x => x!["content"]!.GetValue<string>()));
        Assert.Equal("signed-thinking-秘密",messages[1]!["metadata"]!["editorMessage"]!["agentMessages"]![0]!["providerState"]!["content"]![0]!["signature"]!.GetValue<string>());
        Assert.Equal("C:\\Documents\\Report.docx",visible["metadata"]!["filePath"]!.GetValue<string>());
        state["chats"]![0]!["active"] = "original"; state["revision"] = 2; Assert.Equal(2,await store.SaveEditorSessionAsync(id,1,state));
        visible = (await store.GetAsync(id))!; Assert.Equal("original answer",Assert.Single(visible["messages"]!.AsArray())!["content"]!.GetValue<string>());
        var saved = (await store.LoadEditorSessionAsync(id))!["state"]!; Assert.Equal(2,saved["chats"]![0]!["versions"]!.AsArray().Count);
        Assert.Equal("signed-thinking-秘密",saved["chats"]![0]!["versions"]![1]!["messages"]![1]!["agentMessages"]![0]!["providerState"]!["content"]![0]!["signature"]!.GetValue<string>());
    }

    [Fact]
    public async Task StaleOrFailedSessionWritesLeaveBothSessionAndTranscriptUnchanged()
    {
        using var scope = new AgentTestScope(); var store = new ConversationStore(scope.Environment); var id = (await store.CreateAsync("Report.docx","file"))["id"]!.GetValue<string>();
        await store.SaveEditorSessionAsync(id,0,Session());
        var sessionBefore = await store.LoadEditorSessionAsync(id); var transcriptBefore = await store.GetAsync(id);
        var stale = Session(); stale["chats"]![0]!["versions"]![1]!["messages"]![1]!["text"] = "stale replacement";
        await Assert.ThrowsAsync<IOException>(() => store.SaveEditorSessionAsync(id,0,stale));
        Assert.True(JsonNode.DeepEquals(sessionBefore,await store.LoadEditorSessionAsync(id))); Assert.True(JsonNode.DeepEquals(transcriptBefore,await store.GetAsync(id)));
        // Inject a real database failure after session replacement and transcript deletion.
        using (var db = Open(scope)) { using var command = db.CreateCommand(); command.CommandText = "CREATE TRIGGER reject_fixture_message BEFORE INSERT ON messages WHEN NEW.content='fixture-reject' BEGIN SELECT RAISE(ABORT,'fixture storage failure'); END;"; command.ExecuteNonQuery(); }
        var failing = Session(); failing["chats"]![0]!["versions"]![1]!["messages"]![1]!["text"] = "fixture-reject";
        await Assert.ThrowsAsync<SqliteException>(() => store.SaveEditorSessionAsync(id,1,failing));
        Assert.True(JsonNode.DeepEquals(sessionBefore,await store.LoadEditorSessionAsync(id))); Assert.True(JsonNode.DeepEquals(transcriptBefore,await store.GetAsync(id)));
        var invalid = Session(); invalid["chats"]![0]!["versions"]![1]!["messages"] = new JsonObject();
        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveEditorSessionAsync(id,1,invalid));
        Assert.True(JsonNode.DeepEquals(sessionBefore,await store.LoadEditorSessionAsync(id)));
    }

    [Fact]
    public async Task DeletingAFileConversationCascadesItsManagedSessionAndVisibleMessages()
    {
        using var scope = new AgentTestScope(); var store = new ConversationStore(scope.Environment); var id = (await store.CreateAsync("Report.docx","file"))["id"]!.GetValue<string>();
        await store.SaveEditorSessionAsync(id,0,Session()); await store.DeleteAsync(id);
        Assert.Null(await store.GetAsync(id)); Assert.Null(await store.LoadEditorSessionAsync(id));
        using var db = Open(scope); using var command = db.CreateCommand(); command.CommandText = "SELECT (SELECT count(*) FROM messages WHERE conversation_id=$id) + (SELECT count(*) FROM editor_sessions WHERE conversation_id=$id)"; command.Parameters.AddWithValue("$id",id);
        Assert.Equal(0L,(long)(await command.ExecuteScalarAsync())!);
        await Assert.ThrowsAsync<SqliteException>(() => store.SaveEditorSessionAsync(id,0,Session())); Assert.Null(await store.LoadEditorSessionAsync(id));
    }

    private static SqliteConnection Open(AgentTestScope scope) { var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(scope.Directory,"nawa.sqlite3"),ForeignKeys = true }.ToString()); db.Open(); return db; }
    private static JsonObject Session() => JsonNode.Parse("""
        {"schema":1,"revision":1,"active":"main","chats":[
          {"id":"main","title":"Current chat","active":"revised","versions":[
            {"id":"original","draft":"","messages":[{"role":"assistant","text":"original answer"}]},
            {"id":"revised","draft":"continue later","draftContext":{"imageIds":["local-image"]},"messages":[
              {"role":"user","text":"revised question","attachments":[{"path":"C:\\Documents\\Report.docx"}]},
              {"role":"assistant","text":"revised answer","agentMessages":[
                {"role":"assistant","text":"","toolCalls":[{"id":"call-1","name":"read_document","input":{"documentId":"doc-1"}}],"providerState":{"protocol":"anthropic","model":"fixture-model","endpoint":"fixture-endpoint","content":[{"type":"thinking","thinking":"private protocol content","signature":"signed-thinking-秘密"},{"type":"tool_use","id":"call-1","name":"read_document","input":{"documentId":"doc-1"}}]}},
                {"role":"tool","results":[{"id":"call-1","output":"document content"}]}
              ]}
            ]}
          ]},
          {"id":"other","title":"Inactive chat","active":"other-v1","versions":[{"id":"other-v1","draft":"","messages":[{"role":"user","text":"inactive question"}]}]}
        ]}
        """)!.AsObject();
}
