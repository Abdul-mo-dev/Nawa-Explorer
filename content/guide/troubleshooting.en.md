# Troubleshooting

Read the visible error before repeating an action. Nawa distinguishes model/tool failures, document conflicts, and failure to save an already completed result. Repeating a write task can repeat its real effect.

## Models, accounts, and tools

In **Settings → AI models**, check the enabled profile, API protocol, base URL, exact model identifier, credentials, and capabilities. Test connection, then try a small real request. A successful model-list request does not establish tool/image/reasoning/embedding support. A website subscription may not include API use. For a local model, inspect the configured executable, arguments, endpoint and process status.

For Google/Microsoft sign-in, verify the desktop application registration, callback, tenant, selected services, account consent, and granted permissions. A configured registration is not yet a connected account. Reconnect after permission changes. Tenant restrictions may differ from tests. No test here authenticates your actual accounts.

For MCP, check the executable and individual arguments or the HTTP URL and credentials. Save and discover tools. A user-configured Node/Python server needs its own runtime; Nawa's native runtime does not install that server automatically. Leave unchanged secrets unchanged to preserve them. See [Connections](connections), [MCP](mcp), and [AI models](ai-models).

## File editing and save conflicts

Read **Format support** in the document toolbar. Modern Office packages and documented binary Word/PowerPoint, RTF, OpenDocument and spreadsheet imports use native C# engines. Installing LibreOffice does not enable unsupported source features. Read the import notice and save an editable modern copy; changing a filename extension alone cannot convert the format. Word 6/95, encrypted or malformed imports are rejected explicitly. Protected/signed documents and unsupported regions can be read-only.

A stale-revision error means another operation changed the session after the editor draft began. Keep your text, inspect the latest version, and deliberately reconcile it. External disk changes also stop an overwrite. Canceling Save as leaves the tab open. If an export says the document changed, repeat it from the current version. The same source cannot be overwritten by an export.

If changes remain after Save, check unapplied fields/forms and the visible error. Native Word typing, cell drafts and slide notes are captured before saving. An interrupted session can leave copies under **See more → Recover unsaved documents**. Restore for review; changed or missing sources require a new destination. Recovery copy failures need disk space/permissions attention and do not mean the original was saved.

## Rendering, OCR, and printing

Install suitable Japanese/Arabic fonts if glyphs are missing. Font substitutions affect Office layout. Unsupported spreadsheet formulas show their status rather than a newly fabricated value. Review complex imported slides/Word layouts before exporting.

HTML preview needs the OS web component; Source editing still works without it. Scripts and remote content are separately disabled until enabled. Formatted editing may be unavailable for complex source to preserve its markup; use Source. Native Markdown diagrams/math do not need Node or a browser renderer.

OCR uses the Windows system API. Check that this is a signed MSIX installation with package identity on Windows 10 version 2004 or later, that the PC is approved, and that Windows has the selected OCR language installed. The status names a missing requirement; portable builds and other operating systems cannot invoke this provider. Choose Auto or one installed language, not a combined model code. Smaller images or fewer pages can resolve image/page/time limits. Extraction recognizes scanned and mixed text-and-image PDF pages and removes overlapping duplicates; review the recognized names and numbers. Windows does not return a confidence score. See [PDF](pdf) and [Install](install).

Printing requires a usable OS printer. Windows uses the print dialog/spooler; Linux/macOS use CUPS. Canceling a dialog sends no job. A saved PDF can be reviewed separately if a printer is unavailable. Digital-signature integrity does not mean a certificate is trusted by every recipient.

## Knowledge, analytics, and results

For a missing search result, inspect the source state, selected workspace/files, extraction warning, fingerprint, embedding model, and backend. Reindex after source/model/chunk changes. Changed or missing sources are not silently represented as current evidence. The configured MyAgent backend may need its own URL/token and availability.

Analytics imports require a reviewed schema and unchanged source hash. Preview again if the file changed. Use explicit key/grain/type choices for joins and aggregation. A rejected mutation or failed calculation does not commit a partial dataset. Analytics exports require a new explicit destination; existing files are not overwritten.

If a completed conversation cannot save its receipt, resolve disk/profile access and use **Retry save**. This persists the completed result without replaying its tools. Verify artifacts from Results; deleted or changed files can legitimately be marked missing or changed.

## Startup, profile, and reporting

The desktop and CLI cannot concurrently own one profile. Close the other process or choose a separate `NAWA_DATA_DIR`/CLI data directory. Release Windows builds retain signed PC approval. Keep the full published folder, native libraries, Content, licenses, and language data together.

Open **Settings → About Nawa** for diagnostics. Include the exact action, format, error, OS, and a small nonprivate example. Review paths, account information and transcripts before sharing. In a narrow window, use **View → Navigation pane** to hide navigation, close the Details pane, or widen the window. History is a floating menu. See [Install](install) and [Tabs and windows](tabs-and-windows).
