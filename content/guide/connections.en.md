# Connected accounts

Use **Settings → Connections** to connect Gmail, Google Drive, Outlook Mail, OneDrive and Microsoft Teams. Accounts are separate from AI model profiles. You sign in to Google or Microsoft in your browser; Nawa stores account tokens in the host's protected credential store.

The settings window and account controls are native desktop UI. Your default browser is opened only for the provider's sign-in and consent. Nawa does not ask you to paste a Google or Microsoft password into its settings.

## Configure and connect

This distribution requires registered OAuth application credentials. If the provider card is not configured, choose **Application registration** and enter the application details supplied by your administrator or your own app registration.

Select **Save** to apply application-registration changes before connecting. **Discard changes** abandons the draft. Saving an application ID does not itself sign in or grant access to an account.

For Google, use a desktop application client ID and, when supplied by the registration, its client secret. Enable the Gmail and Drive APIs that you intend to use and configure the consent screen or test users. For Microsoft, use a public desktop application's client ID and the required tenant: `common`, `organizations`, `consumers`, or a tenant UUID. Microsoft client secrets are not used by this desktop flow. Register the desktop loopback redirect `http://localhost/oauth/callback`; Nawa selects an available local port during sign-in. The app registration and organization must allow the requested delegated permissions.

1. Select Google or Microsoft as the account provider.
2. Select the services you need and choose **read** or **read-write** access for each selected service.
3. Select **Connect account** and complete the provider's sign-in and consent in the browser.
4. Return to Nawa and inspect the account status and the access shown for each service. The provider may grant fewer permissions than requested.

Sign-in expires after five minutes. Use **Cancel** to stop a pending attempt. Use **Reconnect** if authorization needs renewal or you need additional service access; reconnect with the same account. To add a different account, use **Connect account**. Teams messaging requires an eligible work or school account; organization policy or administrator consent can block access. The built-in Microsoft integration uses the global Microsoft cloud.

## What the agent can do

| Service | Read access | Additional actions with read and write access |
| --- | --- | --- |
| Gmail and Outlook Mail | Search messages, read bodies and attachment metadata, download file attachments | Create drafts and send new plain-text emails with attachments |
| Google Drive | Search files, download content, export supported Google documents | Upload a local file or text; replace content by an explicit file ID |
| OneDrive | Search the account's drive and download files | Upload files or text; replace content by an explicit file ID |
| Teams | List existing chats, joined teams and channels; read chat/channel messages and channel-thread replies | Send text to an existing chat/channel or reply to a specific channel message |

In a conversation, specify the account and outcome: “Find the latest three invoices in my work Outlook account, read their PDF attachments and summarize the amounts.” Reading uses the permissions you granted. Drafting, sending and uploading each require an approval showing the exact operation and arguments. Review recipients, account, content, attachments and destination before approving.

For a Teams channel reply, identify the team, channel and original message. Nawa uses that message's `replyToId` to read or post its thread replies. Chat messages and channel thread replies are separate destinations; review the target in the approval card.

A saved draft remains in the provider's mailbox. Open Gmail or Outlook to review and send it; this integration does not send an existing saved draft. Sending a message means the provider accepted the request, not that the recipient received it. If a send or upload is interrupted and the result is uncertain, inspect the provider before retrying. Nawa does not automatically repeat these writes.

## Files, permissions and limits

Downloaded files are saved under Nawa's local connection-artifact directory and returned as file paths. Ask the agent to read the downloaded document with its document tools. A search hit, filename or attachment listing is not the file's contents. Text extraction can omit layout or unsupported content. Supported images, scanned PDF pages and image regions on mixed PDF pages can use the Windows system OCR provider when its package, PC approval and installed-language requirements are met. Embedded and recognized text are deduplicated by position. Review recognition warnings and important words or numbers; Windows supplies no confidence score. See [PDF](pdf).

The document engines read modern Office packages, PDF, Markdown, HTML, supported text, images and email. OpenDocument (`.odt`, `.ods`, `.odp` and supported templates), binary spreadsheets (`.xls`, `.xlsb`), Word 97–2003 (`.doc`, `.dot`), RTF, legacy PowerPoint (`.ppt`, `.pps`, `.pot`) and Hangul HWP5/HWPX use native C# import adapters without LibreOffice. Imported files retain their original source and require Save as for edits; format and extraction limits still apply. Unsupported or encrypted attachments return explicit notices/errors. See [Files and formats](file-ops) and [Install](install).

Google Docs, Sheets and Slides normally export as DOCX, XLSX and PPTX. Export formats and provider-side limits still apply. Creating a OneDrive file fails on a same-name conflict; replacing existing content requires the file ID. Cloud connections do not automatically synchronize or mount folders into your workspace.

| Item | Nawa limit |
| --- | --- |
| Cloud download or upload | 25 MiB per file; provider limits can be lower |
| Outgoing email | Up to 50 recipients and 10 attachments |
| Gmail attachment total | 20 MiB before MIME encoding |
| Outlook direct attachment total | 3 MiB; use the provider's app for larger attachments |
| Teams message | 28,000 characters |

Mail deletion, calendar actions, automatic sending schedules, creating Teams chats and arbitrary SharePoint site discovery are not part of these tools. Use the provider's application for those operations. **Disconnect** removes Nawa's local account and tokens. To revoke consent at the provider as well, remove the application from your Google or Microsoft account permissions.

Content you ask the agent to analyze can be sent to your selected model provider. See [AI models](help://ai-models) and [The general agent](help://general-agent).
