# Presentations

The native slide editor has a slide list, a visual canvas, an object inspector, and expandable **Speaker notes**. Its Office-style ribbon groups actions under **Home**, **Insert**, **Draw**, **Design**, **Transitions**, **Animations**, **Slide Show**, **Review** and **View**. Home manages slides and selected objects; Insert includes the DrawingML shape gallery, tables, pictures, charts and media. Review opens presentation-wide replacement and speaker notes. View exports a current PDF or the selected slide as PNG, checking document/draft freshness before writing. The compact command groups open as labeled dropdowns when space is limited; tab headers stay on one scrolling row. Collapse or expand the command band with the arrow or **Ctrl+F1**.

The compact quick-access bar provides **Save**, **Undo**, **Redo** and **Print** around the document title. Open **File** at the start of the ribbon for **Save as**, opening/creating documents, print, conversion/export, format support and closing the tab. Convert and File chat also have direct controls when space permits; Print and Convert remain available in File at narrow widths.

## Open and arrange slides

Open PPTX, PPTM, PPSX, PPSM, POTX, or POTM. ODP and OTP use the native OpenDocument adapter. Legacy PPT, PPS, and POT use Nawa’s native C# MS-PPT/OfficeArt importer; no Office, LibreOffice, Node, or external conversion process is required. Imports open as editable copies that require Save as to PPTX; the original is retained.

Select a slide in the list. Add slide creates a slide; Duplicate copies the selected slide, its notes, and its editable chart data. Delete removes it from the session. **Slide** also moves the slide, changes its background, applies an existing master layout, and configures transitions. **Use the layout’s placeholder positions** resets inherited placeholder placement when applying a layout. Master decorations, layout styles and group transformations are resolved for preview. **Design → Themes** applies real theme colors and font defaults; direct object formatting can override them. **Edit slide master** changes the linked master's background and title/body/other text defaults, inserts shared text, and edits or removes supported top-level text/shape/picture objects. These edits affect every slide using the same master or layout. Use master background on this slide removes its individual background override. Coordinates are inches; nested group members, live-field text and creating arbitrary new masters/layouts remain outside this editor. Undo reverses applied changes before saving.

## Edit objects on the canvas

**Draw** provides Pen, Highlighter, Stroke eraser and Select. Choose a color and width, then drag on the slide. A completed gesture becomes an editable vector shape, and the translucent highlighter uses 35% opacity. The eraser removes the whole stroke you touch; Clear slide ink removes only ink. Select returns to ordinary move/resize controls. Each gesture supports document Undo/Redo and is included in saved PowerPoint, PNG and PDF output. A stroke supports up to 4,096 points and 0.25–36 point width; draw shorter strokes if the limit is reached. Pressure variation and handwriting recognition are not supported.

Use **Text**, **Shapes**, **Picture**, **Table**, or **Chart** to insert an object. Shapes include rectangle, ellipse, triangle, arrow, and star. Select an object on the canvas; drag to move it, or drag its lower-right handle to resize. Double-click a text object to focus its text field in the inspector.

The inspector provides text, position and dimensions in inches, fill, text color, font size, and Apply actions. It also contains Bring to front, Send to back, Duplicate object, and Delete object. Imported master/layout objects and unsupported grouped content can appear on the canvas without being individually editable there; use the dedicated master editor for supported shared objects.

For a table, paste tab-separated rows into the Table menu. Select the table and use row, column, and Cell text controls to update a cell. The canvas and PDF use the saved column widths, row heights, merged areas, right-to-left column order, cell margins, rich text, fills and borders. Built-in and embedded table styles resolve theme colors and first/last row, column and banding rules. New tables save a standard PowerPoint table style. Cell picture/pattern fills, 3D bevels and complete Office automatic row-height behavior are not reproduced.

Charts support column, bar, line, pie, doughnut, area, scatter, bubble, radar, stock, surface and combination authoring. The menu explains each data layout and loads the current chart’s data when editing. Supported imported chartEx funnel, waterfall, histogram/Pareto, box-and-whisker, treemap and sunburst data can also render. The shared vector renderer uses source date labels, theme colors, supported rotated axis labels and chart data tables. It retains the original chart parts and does not refresh external workbooks. Secondary pie splitting and full 3D projection have explicit limits.

## Notes and presentation mode

Expand **Speaker notes** and enter notes for the selected slide. They remain a draft until the document applies or saves its edits; changing the selection keeps each slide's notes attached to that slide.

**Present** opens a full-screen native timed slideshow at the selected slide. Right/Down/Space/Page Down or a left click runs the next click-animation group, then advances the slide if click advance is enabled. Previous/Left/Up/Page Up returns to the previous slide. **Pause** or P pauses the timeline and currently playing media; Resume continues. Escape closes the show. Automatic slide advance and per-slide narration are honored when timings/narration are enabled in the presentation.

## Transitions and object animation

Under **Slide → Transition**, choose none, cut, fade, push, wipe, split, cover, pull or zoom, its direction and duration, and optional timed advance. Select an editable object and open **Animation** in its inspector. Choose appear, fade, wipe, motion, rotate, scale or fill color; then on-click, with-previous or after-previous timing, delay, repeat and optional auto-reverse. Apply replaces that object’s effects unless Append is checked. Clear removes its effects while protecting unrelated targets. Motion paths use slide-relative `M/L/C/Q` coordinates; they are not file paths.

These are standard PowerPoint timing parts with real native playback. Imported effects that require unsupported expressions, triggers or filters remain in the file and produce a limitation notice; some visual filters use a stated fade fallback. This is not full parity with every PowerPoint animation preset.

## Embedded audio, video and narration

**Media** embeds a local audio or video file, up to 32 MiB. Select it and use **Preview media**, or click its visible play control during the slideshow. The native player provides play/pause, seek and volume. Narration and another media object can play together. Windows packages include the native VLC decoder; Linux/macOS report unavailable playback when native libvlc is absent. Remote linked media is retained without fetching its URL, and playlists/unsupported containers are refused.

Use **Narration → Record narration** on Windows to open the recording window. Recording begins only when you press **Record**. Pause excludes that time from the WAV; Resume continues the same take. Stop lets you review it, choose New take or **Use recording**. Recording uses the default microphone and is bounded to about 17 minutes per slide. **Import WAV narration** works on every desktop platform. **Advance after narration** saves automatic slide advance using the WAV’s measured sample duration. Replacing/removing narration changes only that slide’s narration and its playback events; other audio and animations remain. Closing the recording window releases the microphone. PDF and PNG are static snapshots and do not include audio playback.

## Picture crop and 3D models

Select a picture and use **Crop** to change edge percentages or reset cropping. The original image bytes remain embedded. **3D model** imports a bounded local `.glb`, renders its geometry with native C#, and stores a PowerPoint-compatible 3D object plus a raster fallback. The object inspector lets you rotate and zoom the view; this updates the fallback while retaining the original GLB. Static geometry, base-color textures, morph weights and skin bind poses are supported. Animation tracks, Draco compression and full PBR effects are not played. Required unsupported extensions are rejected explicitly. Models never fetch external buffers or textures.

## Export, print, and save

**Export PDF** exports all slides. **PNG** exports the selected slide. Print or Ctrl+P prepares the current visual snapshot and opens the system print workflow. Outputs are separate files; exporting does not mark the source presentation as saved.

Save writes the presentation; Save as chooses another compatible file. Original import files remain intact. If another application changes the file, the save stops and retains local work. Unsaved work participates in recovery. Review recovered copies before saving, especially if the source moved or changed.

The renderer resolves theme colors/fonts, master/layout inheritance and nested group transforms, and uses native text shaping for mixed Latin, Japanese and Arabic. All 187 standard DrawingML preset paths and supported custom paths render as geometry. SmartArt uses its saved diagram drawing when present; without one, a clearly identified semantic node-text fallback is shown. The table limits listed above, advanced effects, vertical glyph orientation and font substitution can still differ from PowerPoint. Read the current rendering warnings and review exported output. Nawa does not execute presentation macros.

Use **File chat** to inspect the current presentation or request reviewed slide operations. See [Files](help://file-ops), [Tabs and windows](help://tabs-and-windows), and [AI panel](help://ai-panel).

## Import a legacy PowerPoint presentation

Open the PPT, PPS, or POT file normally. The importer follows the current saved slide order and reconstructs real editable text, supported autoshapes and freeforms, master decorations, picture bytes and cropping, supported fills, lines, bullets, numbering, and text-run formatting. Group members keep their transformed positions but are flattened into individual shapes. Review the import warnings, select and edit the converted objects, then use **Save as** to create a PPTX file. Export and print use the same native renderer as other presentations.

Encrypted, corrupt, excessively nested, or oversized inputs stop with an explicit error. The native legacy adapter does not recreate old speaker notes, animation timelines, transitions, hyperlinks, OLE behavior, shadows/3-D effects, or unsupported header/footer fields. It never runs or copies macros. Original fonts and advanced effects can change appearance, so review the output before sharing it. These restrictions concern importing the old binary format; they do not disable editing features available in a modern PPTX.
