# AI models

Open **Settings → AI models** in the main content panel. **Local models** manages server profiles, downloads and binaries; **Remote APIs** manages endpoints and credentials. Model edits remain drafts until Save. Switching settings sections retains drafts, and closing the application checks unsaved changes. Conversations use the official Copilot SDK and its bundled runtime.

Gemini chat now uses the Copilot adapter for Google Interactions. Confirm that your endpoint and model support Interactions using the checkbox in the model form. Earlier GenerateContent profiles are not silently migrated; the model-list connection test does not establish this compatibility.

## Add a model

1. Select **Add model** and enter a name you will recognize in the chat model selector.
2. Select the API protocol used by the service. Enter its API base URL and exact model identifier.
3. Enter the API key if the service requires one. Local servers often do not require a key.
4. Select the capabilities the actual model supports, set its output and context limits, and leave **Enabled** selected.
5. Select **Save**, then **Test connection** on the saved card. Choose a chat-capable profile in the chat composer or set its default in **Settings → General**. Image and embedding profiles are selected in their own settings sections.

| API protocol | Typical base URL | Use |
| --- | --- | --- |
| `openai` — OpenAI-compatible Chat Completions | `https://api.openai.com/v1` or your compatible server's `/v1` URL | Chat Completions services and local compatible servers |
| `responses` — OpenAI Responses | `https://api.openai.com/v1` | The Responses API, including supported reasoning and tool models |
| `anthropic` — Anthropic Messages | `https://api.anthropic.com` | Anthropic's native Messages API |
| `gemini` — Google Interactions | `https://generativelanguage.googleapis.com/v1beta` | Google's native Gemini API |

Use the model identifier supplied by your provider. A profile name is only a label. A subscription to a chat website does not supply an API key or API billing automatically. For a gateway, use the protocol and URL that the gateway documents.

**Test connection** requests the provider's model list. It checks reachability and authorization for that endpoint; it does not generate a message or certify every capability. A compatible service without a model-list endpoint may fail this test even if its generation endpoint works.

## Capabilities and generation settings

Enable **Chat** for conversation profiles and **Tool calls** when the model supports function calls. **Image input** allows image attachments to be sent as images. **Embeddings** identifies a profile suitable for semantic knowledge search. **Generate images** identifies a profile for the image-generation controls; those controls require an OpenAI-compatible image API. These switches describe capabilities; they cannot add capabilities to a model.

Temperature controls variation when the provider accepts it. Maximum output tokens limits a response. Context window describes the model's available input and output budget. Use limits supported by the model. The Copilot SDK manages live conversation compaction and session resumption. Importing a conversation created by an earlier runtime uses a bounded history snapshot; Nawa retains the full visible conversation in SQLite even when only part of it enters model context.

Under the reasoning settings, leave **Reasoning effort** at its default unless the provider supports your chosen value. **Use the provider’s default temperature** is useful for models that reject that parameter. An explicit Anthropic thinking budget must be at least 1,024 tokens and smaller than maximum output tokens. Thinking budgets and reasoning levels are provider-specific; unsupported combinations return a provider error.

## Image generation and editing

Create an enabled profile with **Generate images**, the image model's exact identifier, its API base URL, and any required API key. Select it in **Settings → Search & media** to save the default as `imageModelId`. The main Generate images page lets you choose a different image profile for that request. Image-only profiles do not appear in the chat model selector.

Nawa appends `/images/generations` to this base URL for text-to-image requests. Requests with up to four reference images use multipart upload to `/images/edits`. These are OpenAI-compatible images endpoints, independent of the profile's chat protocol setting. A working native Anthropic or Gemini chat profile does not supply native image-generation support. Verify the chosen image model supports the required endpoint, sizes, number of references, and account permissions.

On the native **Media** page, select an image model, enter a prompt and choose a supported size. You can attach up to four local reference images and request a transparent background. References use the image-edit endpoint; a transparency request does not guarantee that an unsupported provider returns an alpha channel. Check the preview before saving. See [Settings and media](help://settings-integrations) for those workflows.

**Test connection** does not verify image quality, editing, transparency or billing access. Start with a small request supported by the selected image service.

## Embeddings and credentials

An embedding profile can use an OpenAI-compatible embeddings endpoint or Gemini. Enter an **Embedding model** if it differs from the profile's main model; for an embedding-only profile the main model identifier can be used. Select the saved profile in **Settings → Knowledge**, then index the workspace. Anthropic chat profiles need a separate embedding provider.

Change **Embedding model revision** and reindex when a local or hosted embedding model is replaced behind an unchanged identifier. This prevents incompatible vectors being treated as the same index.

Keys are kept in the desktop's protected credential store: Windows uses protection tied to the Windows account; other supported development platforms use a password-encrypted profile vault. A vault password is not sent to model providers. When editing a profile, a blank API-key field preserves its saved key. Disabling a profile removes it from available selections. Deleting a profile removes its configuration and key; it does not delete conversations or downloaded model files.

For a model running on this computer, see [Local models](help://local-models).
