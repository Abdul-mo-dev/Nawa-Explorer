# Local models

Nawa can use an installed model server through an OpenAI-compatible API. The same model profile works whether you launch the server yourself or let Nawa start its executable. Local model files and server software must already be installed; this version does not download a runtime or model weights for you.

Nawa's interface and agent run natively in C#/.NET. Your chosen model server is a separate service. Its runtime requirements depend on that server and do not become a requirement for Nawa when you use a hosted model.

## Connect to a running server

1. Start your model server with a model that fits the computer's memory. Note the address, port and model identifier it exposes.
2. Open **Settings → AI models → Add model**.
3. Choose **OpenAI-compatible Chat Completions**, enter the model identifier, and set the base URL, for example `http://localhost:8080/v1`.
4. Supply an API key only if your local server requires it. Select **Chat**, and select **Tool calls** or **Image input** only when the loaded model and server support them.
5. Save, test the connection, and choose the profile in the chat composer.

The base URL must point to the API root, not a web dashboard. Match the configured port and API path exactly. The model identifier may be a server alias rather than the model file's filename.

## Let Nawa start and stop the server

Edit the profile and use the **Local runtime** fields. Enter the full path to the installed server executable. Enter **one argument per line**. For a server that accepts these options, the arguments could be:

```text
--model
C:\Models\my-model.gguf
--port
8080
```

Use the arguments required by your actual server. A path containing spaces still occupies one line; do not add shell quotes around it. These are executable arguments, not a shell script.

Select **Save** to apply the profile draft; **Discard changes** leaves the existing settings unchanged. **Start** launches the saved executable and arguments; **Stop** ends the process and its child processes. **Logs** shows the retained startup and diagnostic output. Nawa manages only processes it starts. A server you started elsewhere continues running independently. Closing Nawa also stops model processes that it owns.

The running indicator means the process exists, not that model loading has finished. Allow time for loading, then test the connection. If startup fails, check the executable path, model path, available memory and whether another process already uses the port. Changing the profile does not restart an already running server; stop and start it to apply runtime argument changes.

## Choose capabilities and limits

Tool use requires both a suitable model and the server's correct tool-calling template. If a model answers in prose instead of calling tools, verify those two settings. The capability checkbox cannot fix an incompatible chat template. Vision requires a vision model and any extra components required by its server.

Set a context window supported by the loaded model and your available memory. A larger context consumes more resources; it does not improve every answer. Set an output limit that fits inside it. If the server rejects temperature for your model, use **Use the provider’s default temperature** in the profile's reasoning settings.

For local semantic search, configure a compatible embedding endpoint and select the embedding profile in **Settings → Knowledge**. Reindex after changing the embedding model. When its identifier stays unchanged, also change **Embedding model revision**.

## What stays local

Prompts go to the configured model endpoint. Choosing a local model does not disable other network features: web search, connected Gmail/Drive/Microsoft services, remote MCP servers and cloud image generation contact their configured services when used. The agent asks for approval before file changes, shell commands and other operations that require review.

For the profile fields and supported API protocols, see [AI models](help://ai-models).
