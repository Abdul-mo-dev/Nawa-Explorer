# Local models

Open **Settings → AI models → Local models** in the main panel. Three tabs manage **Profiles**, **Model files**, and **Binaries**. Nawa uses llama.cpp through an OpenAI-compatible local API and the same Copilot SDK harness used for hosted models.

## Start with the recommended model

The recommended chat preset is **NVIDIA Nemotron 3.5 Bolt E4B — UD-IQ3_XXS**, from `unsloth/NVIDIA-Nemotron-3.5-Bolt-E4B-GGUF`. Its file is `NVIDIA-Nemotron-3.5-Bolt-E4B-UD-IQ3_XXS.gguf`. Nawa does not download model weights when it opens.

1. In **Model files**, choose **Download recommended model**. Review the download size and progress. You can cancel the transfer.
2. In **Binaries**, choose **Find llama.cpp releases**, then a complete archive matching your operating system, processor, and GPU backend. Select **Download and install**. The runtime libraries stay together with the server executable.
3. In **Profiles**, choose **Create recommended profile**. Select the downloaded GGUF and installed `llama-server` executable. You can also browse files installed elsewhere.
4. Set the local port, context size, GPU layers and CPU thread count. `auto` GPU layers uses the server's default; `0` uses the CPU. One argument per line in Advanced options is passed directly to the executable, without a shell. Managed flags such as host, port and model must be changed through their fields.
5. Save, then **Start**. Nawa waits for the server's health endpoint before showing it as running. Startup errors and retained logs appear with the profile. **Stop** ends the process Nawa owns; **Restart** stops it before launching it again.
6. Choose **Use as default** or select the profile in a conversation. The first saved local chat profile becomes the default only if a default was not already configured.

The preset does not guarantee that every llama.cpp release supports this model architecture. Choose a suitable current server build and inspect its startup logs if loading fails. Memory use depends on the model, context size and backend. The model's actual tool-calling behavior determines how reliably it can carry out agent tasks.

## Download and manage files

Search Hugging Face by name, open an `owner/repository`, and choose a GGUF file from its catalog. Downloads are pinned to the repository revision shown by the catalog. Installation checks the published SHA-256, byte count and GGUF header. A mismatched or cancelled download is not installed. The recommended shortcut also checks its recorded publisher hash; a changed publisher file must be reviewed in the repository list.

Binary downloads come from official llama.cpp releases and require a published SHA-256. Archives are extracted into their own package directories; traversal, external links and special entries are rejected. In-package Unix library links are materialized from the verified included files. Complete packages can be removed through Binaries. Model files can be removed through Model files. A file in use by a saved profile must first be detached from that profile. Removing a profile keeps its downloaded files.

A download begins only after you select its action. Remote model API credentials are not sent to the model or binary download hosts.

## Chat and embedding profiles

Choose **Chat** or **Embedding** as the profile's purpose. Embedding profiles can specify pooling and have a separate default used by Knowledge. Changing an embedding model requires reindexing existing sources. The chosen server and GGUF must support that purpose; a checkbox cannot add model capabilities.

Enable **Start this server when Nawa opens** only for profiles you want started automatically by the desktop. Startup does not delay the main window. Each profile uses a distinct port. A running profile must be stopped before its launch settings are changed. Closing Nawa stops servers it owns; servers launched elsewhere are independent.

To connect to an existing local service without managing its files or process, use **Remote APIs → Add model**, select its API protocol, and enter its endpoint, for example `http://127.0.0.1:8080/v1`.

## Network and protection

Choosing a local model routes model requests to that endpoint. Web tools, cloud accounts and remote MCP servers remain separate connections. **Settings → General → MXC protection** can block agent-tool network access and restrict agent file/process access while retaining the explicitly configured model connection. The model server itself is an administrator-managed application process, not an agent command sandbox.

See [AI models](help://ai-models) for provider settings and [Settings](help://settings-integrations) for protection controls.
