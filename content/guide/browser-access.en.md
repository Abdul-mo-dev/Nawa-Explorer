# Browser use and HTML preview

Nawa's desktop interface is native Avalonia. Conversations, files, settings, Office editors, analytics, recovery and the guide do not run in a web shell. This edition does not expose a multiuser browser interface or the old remote web-editor service.

## Account sign-in and external links

Google/Microsoft connections open the provider's sign-in page in the system browser. Complete consent and return to Nawa to check the account. A temporary local OAuth callback is not a browser-hosted Nawa UI. External links open only through the corresponding link action; closing a browser does not disconnect the account.

The agent can use web HTTP tools and explicitly configured MCP browser tools. Their returned content and access are governed by the tool's configuration. Merely opening Nawa does not create a privileged browser automation session.

## HTML documents

Open an HTML document and select Preview or Split to load its current draft in the operating system web component. Windows uses WebView2, Linux uses WebKitGTK, and macOS uses WKWebView. Source editing remains available if that optional component is absent.

**Run document scripts** and **Load remote content** are separate opt-in controls. Preview has no Nawa API/credential bridge. Links navigating outside the document are intercepted and can be opened explicitly with **Open selected link**. Local preview assets are confined to the document's directory; active or remote content cannot silently gain application file access.

Use Export PDF or the document Print command for output from the loaded preview. Read [HTML](html) for formatted-editing and output behavior. Markdown diagrams/math and the user guide use native rendering and do not require this web component.

To use the desktop from another computer, use an appropriate OS remote-desktop arrangement. Publishing this solution does not start a LAN web server. See [Connections](connections), [Install](install), and [MCP](mcp).
