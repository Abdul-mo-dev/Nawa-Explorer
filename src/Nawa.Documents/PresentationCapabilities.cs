using System.Text.Json.Nodes;

namespace Nawa.Documents;

public static class PresentationCapabilities
{
    public static JsonObject Get()
    {
        var operations = new JsonArray();
        void Add(string name, string description, string example) => operations.Add(new JsonObject { ["name"] = name, ["operation"] = name, ["description"] = description, ["mutating"] = true, ["example"] = JsonNode.Parse(example) });
        Add("set_slide_text", "Edit a slide text shape, preserving geometry and unrelated package parts.", """{"slideId":"256","shapeId":"2","text":"Quarterly review"}""");
        Add("replace_text", "Replace text across slide paragraphs, retaining existing runs.", """{"find":"old","replace":"new","matchCase":true}""");
        Add("add_slide", "Append a slide using the existing first layout.", """{"title":"Summary","text":"First point\nSecond point"}""");
        Add("move_slide", "Move a slide to a zero-based position.", """{"slideId":"256","index":1}""");
        Add("duplicate_slide", "Duplicate a slide and its notes while retaining media/layout relationships.", """{"slideId":"256"}""");
        Add("delete_slide", "Remove a slide, keeping at least one.", """{"slideId":"256"}""");
        Add("insert_text_box", "Insert positioned text; dimensions are inches and font size is points.", """{"slideId":"256","text":"Summary","x":1,"y":1,"width":8,"height":1,"fontSize":28}""");
        Add("insert_shape", "Insert one of the 187 standard DrawingML preset geometries. Custom imported paths are rendered and retained.", """{"slideId":"256","geometry":"roundRect","x":1,"y":2,"width":3,"height":2,"fill":"#2563EB"}""");
        Add("insert_ink", "Insert a pen/highlighter stroke as editable DrawingML custom geometry. Points are slide inches, width is points; highlighter alpha is 35%. Supports 1–4,096 points.", """{"slideId":"256","tool":"pen","color":"#2563EB","width":2,"points":[{"x":1,"y":2},{"x":2,"y":2.5}]}""");
        Add("erase_ink", "Remove selected Nawa ink strokes or all ink on one slide, leaving unrelated objects intact.", """{"slideId":"256","shapeIds":["4"]}""");
        Add("insert_image", "Insert a bounded embedded image, with no external resource fetch.", """{"slideId":"256","base64":"<encoded image>","x":1,"y":2,"width":4,"height":3}""");
        Add("insert_table", "Insert a DrawingML table from string cells.", """{"slideId":"256","rows":[["Item","Value"],["Revenue","1250"]],"x":1,"y":2,"width":8,"height":3}""");
        Add("set_table_cell", "Set a zero-based table cell.", """{"slideId":"256","shapeId":"4","row":1,"column":1,"text":"1500"}""");
        Add("insert_chart", "Create an editable column, bar, line, pie, doughnut, area, scatter, bubble, radar, stock, surface or combination chart with literal series data.", """{"slideId":"256","type":"column","title":"Revenue","categories":["Q1","Q2"],"series":[{"name":"Sales","values":[10,20]}],"x":1,"y":2,"width":8,"height":4}""");
        Add("update_chart", "Replace the selected chart's data and type from a reviewed series set.", """{"slideId":"256","shapeId":"5","type":"line","categories":["Q1","Q2"],"series":[{"name":"Sales","values":[12,25]}]}""");
        Add("set_shape_bounds", "Move, resize or rotate a shape using inches/degrees.", """{"slideId":"256","shapeId":"2","x":1,"y":1,"width":8,"height":1,"rotation":0}""");
        Add("format_shape", "Set fill, outline, font, size, color, emphasis and paragraph alignment.", """{"slideId":"256","shapeId":"2","fontSize":32,"bold":true,"color":"#111111","alignment":"ctr"}""");
        Add("duplicate_shape", "Duplicate and offset a shape.", """{"slideId":"256","shapeId":"2"}""");
        Add("delete_shape", "Delete the selected editable shape.", """{"slideId":"256","shapeId":"2"}""");
        Add("order_shape", "Move a shape to front or back.", """{"slideId":"256","shapeId":"2","direction":"front"}""");
        Add("set_background", "Set the slide background RGB color.", """{"slideId":"256","color":"#FFFFFF"}""");
        Add("clear_slide_background", "Remove this slide's background override so it inherits its layout/master background.", """{"slideId":"256"}""");
        Add("set_theme", "Apply a native Office, Facet, Ion or Retrospect theme to presentation theme parts and text defaults; direct object formatting remains explicit.", """{"preset":"office"}""");
        Add("set_master_background", "Set or clear the selected slide master's background; all slides using it may change unless they override the background.", """{"slideId":"256","color":"#F5F7FA"}""");
        Add("set_master_text_style", "Set title/body/other text defaults on the selected slide's master.", """{"slideId":"256","kind":"body","fontFamily":"Arial","fontSize":24,"color":"#162236"}""");
        Add("insert_master_text", "Insert actual shared text on the selected slide's master; bounds are inches.", """{"slideId":"256","text":"Company name","x":0.5,"y":6.8,"width":10,"height":0.5,"fontSize":14}""");
        Add("edit_master_shape", "Edit, move, format or remove a top-level text/shape/picture in this slide's linked master or layout. Group members and live fields are refused.", """{"slideId":"256","sourcePart":"ppt/slideMasters/slideMaster1.xml","shapeId":"2","text":"Updated company name"}""");
        Add("set_slide_notes", "Write speaker notes for a slide.", """{"slideId":"256","text":"Explain the source of the forecast."}""");
        Add("set_transition", "Store and play none, cut, fade, push, wipe, split, cover, pull or zoom transitions with click/automatic advance.", """{"slideId":"256","type":"fade","speed":"med"}""");
        Add("set_shape_animation", "Create native click, with-previous or after-previous fade, wipe, appear, motion, rotate, scale or color behaviours. Motion paths use normalized slide coordinates, never file paths.", """{"slideId":"256","shapeId":"2","type":"fade","trigger":"click","durationMs":800}""");
        Add("clear_shape_animations", "Remove behaviours targeting the selected shape without removing unrelated targets.", """{"slideId":"256","shapeId":"2"}""");
        Add("set_picture_crop", "Store non-destructive image crop fractions while retaining original image bytes.", """{"slideId":"256","shapeId":"3","left":0.1,"right":0,"top":0,"bottom":0.1}""");
        Add("set_slide_layout", "Apply an existing master layout; optionally reset placeholder bounds to inherit its geometry.", """{"slideId":"256","layoutPart":"ppt/slideLayouts/slideLayout1.xml","resetPlaceholderBounds":true}""");
        Add("insert_media", "Embed bounded local audio/video with a saved poster. Native Windows playback uses bundled VLC; linked media is never fetched.", """{"slideId":"256","kind":"audio","base64":"<encoded local media>"}""");
        Add("set_narration", "Replace only this slide's narration. Embed audio with standard PowerPoint playback and optional automatic slide advance. PCM WAV duration is validated from samples; other containers require durationMs.", """{"slideId":"256","base64":"<encoded WAV>","autoAdvance":true}""");
        Add("remove_narration", "Remove this slide's narration and its playback events, keeping other audio, animations and slide transition settings.", """{"slideId":"256"}""");
        Add("insert_model3d", "Embed a bounded GLB model and standard PowerPoint 3D object with a native PNG fallback. Static geometry, base-color textures, skin bind poses and morph weights render in C#.", """{"slideId":"256","base64":"<encoded GLB>","x":1,"y":1,"width":5,"height":4}""");
        Add("set_model_view", "Rotate and zoom an embedded GLB model, retaining original bytes and updating its compatible raster fallback.", """{"slideId":"256","shapeId":"5","rotationY":45,"rotationX":10,"zoom":1.2}""");
        Add("set_slide_size", "Set presentation dimensions in inches.", """{"width":13.333333,"height":7.5}""");
        return new JsonObject { ["kind"] = "slides", ["implementation"] = "managed-dotnet", ["create"] = true, ["read"] = true, ["save"] = true, ["undo"] = true, ["redo"] = true, ["operations"] = operations,
            ["ui"] = Input.Strings(["native canvas", "drag and resize", "images and tables", "master/layout inheritance", "standard/custom DrawingML geometry", "speaker notes", "timed slide show", "embedded media", "microphone narration on Windows", "GLB model view", "PDF and PNG export"]),
            ["limitations"] = Input.Strings(["SmartArt uses its saved diagram drawing; missing cached drawings display semantic node text. Advanced animation expressions and unimplemented filters emit warnings and retain source timing.", "Classic charts use stored series values; supported imported chartEx layouts also preview. ChartEx authoring, external workbook refresh, complete 3D chart projection and video export are not available.", "Master/layout edits use dedicated shared-object controls; nested group members, fields and arbitrary master/layout creation remain outside that editor.", "GLB animation tracks, Draco compression and full PBR effects are retained but not played; unsupported required extensions refuse insertion rather than substituting geometry.", "Media decoding is in-process. Linux/macOS currently need an available native libvlc; microphone capture is Windows-only and imported WAV narration works on every desktop platform."]) };
    }
}
