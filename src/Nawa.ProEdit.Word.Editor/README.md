# Retained ProEdit Word controller

This project retains all 35 C# source files from `ProEdit.Word.Editor` at upstream commit `3cc576fe8f33eb60866a341f4f10cf8cd754332e`, version `0.1.0`, under the accompanying MIT license. It preserves the `ProEdit.Word.Editor` assembly/package identity and public API used by the pinned native host.

Only `EditorController.UpdateLayout` differs from the retained upstream C# source. Viewport reflow still computes the layout and dirty pages and notifies the native host, but it uses the existing non-content `Selection` notification without incrementing the document edit version. The content-layout handler is restored before observers are notified, so an observer's synchronous text or formatting edit is not suppressed. Content reflow, selection operations, and undo/redo retain the upstream paths.

The Nawa project file references the existing retained Editing/Layout projects and the same pinned package versions used by Nawa.Documents. `upstream-source.json` records original and current source hashes. The shared license and distribution source inventory are also retained under `content/licenses`.
