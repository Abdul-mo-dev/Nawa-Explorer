# Native Markdown rendering compatibility

Nawa uses MarkView.Avalonia 12.5.0 for its native Markdown control. The Mermaid/SVG extension source is from upstream commit 84a078b66b94fd8b0c435f3da589364ac01c0f73 (MIT). It is compiled in the original friend-assembly names (MarkView.Avalonia.Mermaid and MarkView.Avalonia.Svg) against Svg.Controls.Skia.Avalonia 12.0.0.3 and SkiaSharp 3.119.4, matching Avalonia 12.2.1 and PDFtoImage 5.2.1. The published extension binaries require SkiaSharp 4 and cannot share Avalonia's Skia 3 renderer.

Local changes: use the native system font provider; read SVG resources through MarkView's resource resolver with bounded input; prohibit DTDs, remote references, external image/use hrefs, CSS imports and external CSS urls inside SVGs. Mermaid diagrams still render through the pure managed Mermaider 0.19.0 engine. No browser, Node or Mermaid JavaScript runtime is used for diagrams. Keep the upstream MIT attribution with these files.
