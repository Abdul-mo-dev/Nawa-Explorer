using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using SkiaSharp;

namespace Nawa.Documents;

/// <summary>A bounded glTF 2.0 binary scene with a managed depth-buffer renderer. No browser, script or external resource loader.</summary>
public sealed class NativeGlbModel : IDisposable
{
    private sealed record Vertex(Vector3 Position, Vector3 Normal, Vector2 Uv, Vector4 Color);
    private sealed record Material(Vector4 Color, int Texture, bool DoubleSided, string Alpha, float Cutoff, bool Unlit, Vector2 Offset, Vector2 Scale, float Rotation);
    private sealed record Triangle(Vertex A, Vertex B, Vertex C, Material Material);
    private sealed record Texture(SKBitmap Bitmap, int WrapS, int WrapT);
    private readonly List<Triangle> triangles = [];
    private readonly List<Texture?> textures = [];
    private readonly List<string> warnings = [];
    private bool disposed;
    public Vector3 Minimum { get; private set; } = new(float.PositiveInfinity);
    public Vector3 Maximum { get; private set; } = new(float.NegativeInfinity);
    public Vector3 Center => (Minimum + Maximum) / 2;
    public Vector3 Size => Maximum - Minimum;
    public int TriangleCount => triangles.Count;
    public IReadOnlyList<string> Warnings => warnings;
    public static NativeGlbModel Read(byte[] bytes)
    {
        if (bytes.Length is < 20 or > 32 * 1024 * 1024 || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != 0x46546C67 || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)) != 2 || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)) != bytes.Length) throw new DocumentOperationException("MODEL_FORMAT", "Choose a valid glTF 2.0 binary (.glb) file up to 32 MiB.");
        JsonObject? json = null; byte[]? binary = null;
        for (var position = 12; position < bytes.Length;)
        {
            if (bytes.Length - position < 8) throw new InvalidDataException("A GLB chunk header is truncated."); var length = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(position))); var type = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(position + 4)); position += 8;
            if (length < 0 || length % 4 != 0 || length > bytes.Length - position) throw new InvalidDataException("A GLB chunk has an invalid size.");
            if (type == 0x4E4F534A) { if (json is not null || position != 20 || length > 4 * 1024 * 1024) throw new InvalidDataException("The GLB JSON chunk must be first and within 4 MiB."); json = JsonNode.Parse(bytes.AsSpan(position, length), documentOptions: new() { MaxDepth = 64 }) as JsonObject ?? throw new InvalidDataException("The GLB JSON root is invalid."); }
            else if (type == 0x004E4942) { if (binary is not null || json is null) throw new InvalidDataException("A GLB file may contain only one binary chunk after its JSON."); binary = bytes.AsSpan(position, length).ToArray(); }
            position += length;
        }
        if (json is null || json["asset"]?["version"]?.ToString() != "2.0") throw new InvalidDataException("The glTF asset version is not 2.0.");
        var required = (json["extensionsRequired"] as JsonArray)?.Select(n => n?.ToString() ?? "").ToArray() ?? [];
        var unknown = required.Where(s => s is not ("KHR_materials_unlit" or "KHR_texture_transform" or "KHR_mesh_quantization")).ToArray();
        if (unknown.Length > 0) throw new DocumentOperationException("MODEL_EXTENSION", "The model requires unsupported extensions: " + string.Join(", ", unknown) + ". Its saved preview can still be displayed.");
        var model = new NativeGlbModel();
        try { model.Load(json, binary ?? []); return model; } catch { model.Dispose(); throw; }
    }
    private void Load(JsonObject json, byte[] binary)
    {
        var buffers = Array(json, "buffers").Select((node, index) =>
        {
            var uri = node?["uri"]?.ToString(); byte[] bytes;
            if (uri is null && index == 0) bytes = binary;
            else if (uri?.StartsWith("data:", StringComparison.Ordinal) == true && uri.IndexOf(";base64,", StringComparison.Ordinal) is var marker && marker >= 0 && uri.Length <= 45 * 1024 * 1024) bytes = Convert.FromBase64String(uri[(marker + 8)..]);
            else throw new DocumentOperationException("MODEL_EXTERNAL_RESOURCE", "External model buffers are not downloaded. Embed all resources in the GLB file.");
            var declared = Int(node, "byteLength", -1); if (declared < 0 || declared > bytes.Length || declared > 32 * 1024 * 1024) throw new InvalidDataException("A glTF buffer length is invalid."); return bytes;
        }).ToArray();
        if (buffers.Sum(b => (long)b.Length) > 64 * 1024 * 1024) throw new DocumentOperationException("MODEL_LIMIT", "Decoded GLB buffers exceed 64 MiB.");
        var views = Array(json, "bufferViews"); var accessors = Array(json, "accessors"); var accessorCache = new Dictionary<(int, int), float[]>(); var decodedComponents = 0L;
        (byte[] Buffer, int Offset, int Length, int Stride) View(int index)
        {
            if (index < 0 || index >= views.Count || views[index] is not JsonObject view) throw new InvalidDataException("A glTF buffer view is missing.");
            var bufferIndex = Int(view, "buffer", -1); if (bufferIndex < 0 || bufferIndex >= buffers.Length) throw new InvalidDataException("A glTF buffer index is invalid."); var offset = Int(view, "byteOffset"); var length = Int(view, "byteLength", -1); var stride = Int(view, "byteStride");
            if (offset < 0 || length < 0 || (long)offset + length > buffers[bufferIndex].Length || stride is < 0 or > 252) throw new InvalidDataException("A glTF buffer view exceeds its buffer."); return (buffers[bufferIndex], offset, length, stride);
        }
        float[] Access(int index, int wantedComponents)
        {
            if (accessorCache.TryGetValue((index, wantedComponents), out var cached)) return cached;
            if (index < 0 || index >= accessors.Count || accessors[index] is not JsonObject accessor) throw new InvalidDataException("A glTF accessor is missing.");
            var components = accessor["type"]?.ToString() switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16, _ => throw new DocumentOperationException("MODEL_ACCESSOR", "A model attribute uses an unsupported accessor shape.") };
            if (components != wantedComponents) throw new InvalidDataException("A glTF attribute has the wrong component count."); var count = Int(accessor, "count", -1); if (count is < 0 or > 1_000_000) throw new DocumentOperationException("MODEL_LIMIT", "A model attribute exceeds one million entries.");
            var type = Int(accessor, "componentType"); var size = type switch { 5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4, _ => throw new InvalidDataException("A glTF component type is invalid.") };
            if ((decodedComponents += (long)count * components) > 24_000_000) throw new DocumentOperationException("MODEL_LIMIT", "Model attributes exceed the 96 MiB native decoding budget.");
            var normalized = Bool(accessor, "normalized"); var output = new float[checked(count * components)];
            float Component(byte[] source, int at)
            {
                float value = type switch { 5120 => unchecked((sbyte)source[at]), 5121 => source[at], 5122 => BinaryPrimitives.ReadInt16LittleEndian(source.AsSpan(at)), 5123 => BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(at)), 5125 => BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(at)), _ => BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(source.AsSpan(at))) };
                if (normalized) value = type switch { 5120 => Math.Max(value / 127, -1), 5121 => value / 255, 5122 => Math.Max(value / 32767, -1), 5123 => value / 65535, _ => throw new InvalidDataException("This glTF accessor cannot be normalized.") };
                if (!float.IsFinite(value)) throw new InvalidDataException("A glTF accessor contains a non-finite number."); return value;
            }
            if (accessor["bufferView"] is not null)
            {
                var view = View(Int(accessor, "bufferView", -1)); var offset = Int(accessor, "byteOffset"); var packed = checked(size * components); var stride = view.Stride == 0 ? packed : view.Stride;
                if (offset < 0 || offset % size != 0 || stride < packed || stride % size != 0 || count > 0 && (long)offset + (long)(count - 1) * stride + packed > view.Length) throw new InvalidDataException("A glTF accessor exceeds its buffer view.");
                for (var n = 0; n < count; n++) for (var component = 0; component < components; component++) output[n * components + component] = Component(view.Buffer, view.Offset + offset + n * stride + component * size);
            }
            if (accessor["sparse"] is JsonObject sparse)
            {
                var replacements = Int(sparse, "count"); if (replacements < 0 || replacements > count) throw new InvalidDataException("A sparse glTF count is invalid."); var indices = sparse["indices"]!.AsObject(); var values = sparse["values"]!.AsObject(); var indicesView = View(Int(indices, "bufferView", -1)); var valuesView = View(Int(values, "bufferView", -1)); var indexType = Int(indices, "componentType"); var indexSize = indexType switch { 5121 => 1, 5123 => 2, 5125 => 4, _ => throw new InvalidDataException("A sparse index type is invalid.") }; var indicesOffset = Int(indices, "byteOffset"); var valuesOffset = Int(values, "byteOffset");
                if (indicesOffset < 0 || valuesOffset < 0 || (long)indicesOffset + (long)replacements * indexSize > indicesView.Length || (long)valuesOffset + (long)replacements * components * size > valuesView.Length) throw new InvalidDataException("Sparse glTF data exceeds its buffer view.");
                var previous = -1;
                for (var n = 0; n < replacements; n++) { var at = indicesView.Offset + indicesOffset + n * indexSize; var key = indexType == 5121 ? indicesView.Buffer[at] : indexType == 5123 ? BinaryPrimitives.ReadUInt16LittleEndian(indicesView.Buffer.AsSpan(at)) : checked((int)BinaryPrimitives.ReadUInt32LittleEndian(indicesView.Buffer.AsSpan(at))); if (key <= previous || key >= count) throw new InvalidDataException("Sparse glTF indices must be ordered, unique and in bounds."); previous = key; for (var c = 0; c < components; c++) output[key * components + c] = Component(valuesView.Buffer, valuesView.Offset + valuesOffset + (n * components + c) * size); }
            }
            accessorCache[(index, wantedComponents)] = output; return output;
        }
        var images = Array(json, "images"); var samplers = Array(json, "samplers"); var decodedPixels = 0L;
        foreach (var texture in Array(json, "textures"))
        {
            var imageIndex = Int(texture, "source", -1); if (imageIndex < 0 || imageIndex >= images.Count) { textures.Add(null); continue; } var source = images[imageIndex]; byte[] encoded;
            if (source?["bufferView"] is not null) { var view = View(Int(source, "bufferView", -1)); encoded = view.Buffer.AsSpan(view.Offset, view.Length).ToArray(); }
            else if (source?["uri"]?.ToString() is { } uri && uri.StartsWith("data:image/", StringComparison.Ordinal) && uri.IndexOf(";base64,", StringComparison.Ordinal) is var marker && marker >= 0 && uri.Length <= 22 * 1024 * 1024) encoded = Convert.FromBase64String(uri[(marker + 8)..]);
            else throw new DocumentOperationException("MODEL_EXTERNAL_RESOURCE", "External model textures are not downloaded. Embed the texture images in the GLB file.");
            using var data = SKData.CreateCopy(encoded); using var codec = SKCodec.Create(data);
            if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0 || (long)codec.Info.Width * codec.Info.Height > 16_000_000 || (decodedPixels += (long)codec.Info.Width * codec.Info.Height) > 32_000_000) throw new DocumentOperationException("MODEL_TEXTURE_LIMIT", "Model texture images exceed the bounded native decoding budget.");
            var bitmap = SKBitmap.Decode(codec) ?? throw new InvalidDataException("A model texture could not be decoded."); var samplerIndex = Int(texture, "sampler", -1); var sampler = samplerIndex >= 0 && samplerIndex < samplers.Count ? samplers[samplerIndex] : null; textures.Add(new(bitmap, Int(sampler, "wrapS", 10497), Int(sampler, "wrapT", 10497)));
        }
        var materials = Array(json, "materials").Select(source =>
        {
            var pbr = source?["pbrMetallicRoughness"] as JsonObject; var color = Vec4(pbr?["baseColorFactor"], Vector4.One); var texture = pbr?["baseColorTexture"] as JsonObject; var transform = texture?["extensions"]?["KHR_texture_transform"] as JsonObject;
            if (Int(texture, "texCoord") != 0 || Int(transform, "texCoord") != 0) throw new DocumentOperationException("MODEL_TEXTURE_COORDINATES", "This model requires a texture coordinate set other than TEXCOORD_0.");
            if (source?["normalTexture"] is not null || source?["occlusionTexture"] is not null || pbr?["metallicRoughnessTexture"] is not null) warnings.Add("Normal, occlusion and metallic/roughness texture maps are preserved; native preview uses base color and directional lighting.");
            return new Material(color, Int(texture, "index", -1), Bool(source, "doubleSided"), source?["alphaMode"]?.ToString() ?? "OPAQUE", Float(source, "alphaCutoff", .5f), source?["extensions"]?["KHR_materials_unlit"] is not null, Vec2(transform?["offset"], Vector2.Zero), Vec2(transform?["scale"], Vector2.One), Float(transform, "rotation"));
        }).ToArray();
        var defaultMaterial = new Material(Vector4.One, -1, false, "OPAQUE", .5f, false, Vector2.Zero, Vector2.One, 0);
        var meshes = Array(json, "meshes"); var nodes = Array(json, "nodes"); var scenes = Array(json, "scenes"); var sceneIndex = Int(json, "scene");
        if (json["animations"] is JsonArray { Count: > 0 }) warnings.Add("glTF animation tracks are retained; this native preview renders the authored static scene pose.");
        var active = new HashSet<int>(); var visited = 0; var totalVertices = 0;
        var parents = Enumerable.Repeat(-1, nodes.Count).ToArray();
        for (var n = 0; n < nodes.Count; n++) foreach (var child in Array(nodes[n], "children"))
        { var childIndex = IntegerValue(child); if (childIndex < 0 || childIndex >= nodes.Count || parents[childIndex] >= 0) throw new InvalidDataException("glTF node parents must be unique and in bounds."); parents[childIndex] = n; }
        var globalTransforms = new Dictionary<int, Matrix4x4>(); var resolving = new HashSet<int>();
        Matrix4x4 Global(int index, int depth = 0)
        {
            if (globalTransforms.TryGetValue(index, out var cached)) return cached;
            if (depth > 64 || index < 0 || index >= nodes.Count || nodes[index] is not JsonObject node || !resolving.Add(index)) throw new InvalidDataException("A skin references a cyclic or invalid scene hierarchy.");
            var value = Transform(node) * (parents[index] < 0 ? Matrix4x4.Identity : Global(parents[index], depth + 1)); resolving.Remove(index); globalTransforms[index] = value; return value;
        }
        var skins = Array(json, "skins");
        void Visit(int index, Matrix4x4 parent, int depth)
        {
            if (index < 0 || index >= nodes.Count || nodes[index] is not JsonObject node) throw new InvalidDataException("A glTF scene node is invalid.");
            if (depth > 64 || ++visited > 10000 || !active.Add(index)) throw new DocumentOperationException("MODEL_LIMIT", "The model has a cyclic or excessive node hierarchy.");
            var local = Transform(node); var matrix = local * parent; if (!Matrix4x4.Invert(matrix, out var inverse)) throw new InvalidDataException("A model node has a singular transform."); var normalMatrix = Matrix4x4.Transpose(inverse);
            Matrix4x4[]? jointMatrices = null;
            if (node["skin"] is not null)
            {
                var skinIndex = Int(node, "skin", -1); if (skinIndex < 0 || skinIndex >= skins.Count || skins[skinIndex] is not JsonObject skin) throw new InvalidDataException("A glTF skin is invalid.");
                var joints = Array(skin, "joints"); if (joints.Count is < 1 or > 256) throw new DocumentOperationException("MODEL_SKIN_LIMIT", "A native model skin supports 1–256 joints.");
                var bind = skin["inverseBindMatrices"] is null ? null : Access(Int(skin, "inverseBindMatrices", -1), 16); if (bind is not null && bind.Length != joints.Count * 16) throw new InvalidDataException("Skin inverse bind matrix count does not match its joints.");
                jointMatrices = new Matrix4x4[joints.Count];
                for (var j = 0; j < joints.Count; j++) { var at = j * 16; var inverseBind = bind is null ? Matrix4x4.Identity : new Matrix4x4(bind[at], bind[at + 1], bind[at + 2], bind[at + 3], bind[at + 4], bind[at + 5], bind[at + 6], bind[at + 7], bind[at + 8], bind[at + 9], bind[at + 10], bind[at + 11], bind[at + 12], bind[at + 13], bind[at + 14], bind[at + 15]); jointMatrices[j] = inverseBind * Global(IntegerValue(joints[j])); }
            }
            var meshIndex = Int(node, "mesh", -1);
            if (meshIndex >= 0)
            {
                if (meshIndex >= meshes.Count || meshes[meshIndex] is not JsonObject mesh) throw new InvalidDataException("A glTF mesh is missing.");
                foreach (var primitive in Array(mesh, "primitives").OfType<JsonObject>())
                {
                    if (primitive["extensions"]?["KHR_draco_mesh_compression"] is not null) throw new DocumentOperationException("MODEL_COMPRESSION", "Draco-compressed meshes require a decoder not included in this native preview.");
                    var attributes = primitive["attributes"] as JsonObject ?? throw new InvalidDataException("A glTF primitive has no attributes."); var positions = Access(Int(attributes, "POSITION", -1), 3); var count = positions.Length / 3;
                    if ((totalVertices += count) > 1_000_000) throw new DocumentOperationException("MODEL_LIMIT", "The model exceeds one million preview vertices across all meshes and instances.");
                    var normals = attributes["NORMAL"] is null ? null : Access(Int(attributes, "NORMAL", -1), 3); var uvs = attributes["TEXCOORD_0"] is null ? null : Access(Int(attributes, "TEXCOORD_0", -1), 2);
                    var colorIndex = Int(attributes, "COLOR_0", -1); var colorComponents = colorIndex >= 0 && colorIndex < accessors.Count ? accessors[colorIndex]?["type"]?.ToString() == "VEC3" ? 3 : 4 : 0; var vertexColors = colorIndex < 0 ? null : Access(colorIndex, colorComponents);
                    if (normals is not null && normals.Length != positions.Length || uvs is not null && uvs.Length != count * 2 || vertexColors is not null && vertexColors.Length != count * colorComponents) throw new InvalidDataException("Model vertex attributes have different counts.");
                    var morphWeights = Array(node, "weights"); if (morphWeights.Count == 0) morphWeights = Array(mesh, "weights"); var targets = Array(primitive, "targets");
                    if (targets.Count > 16) throw new DocumentOperationException("MODEL_MORPH_LIMIT", "The model exceeds 16 morph targets per primitive.");
                    var morphs = targets.Select((target, i) => (Weight: i < morphWeights.Count ? FloatValue(morphWeights[i]) : 0, Position: target?["POSITION"] is null ? null : Access(Int(target, "POSITION", -1), 3), Normal: target?["NORMAL"] is null ? null : Access(Int(target, "NORMAL", -1), 3))).ToArray();
                    if (morphs.Any(m => m.Position is not null && m.Position.Length != positions.Length || m.Normal is not null && m.Normal.Length != positions.Length)) throw new InvalidDataException("Morph target counts must match the mesh vertices.");
                    var joints0 = jointMatrices is null ? null : Access(Int(attributes, "JOINTS_0", -1), 4); var weights0 = jointMatrices is null ? null : Access(Int(attributes, "WEIGHTS_0", -1), 4);
                    var joints1 = jointMatrices is not null && attributes["JOINTS_1"] is not null ? Access(Int(attributes, "JOINTS_1", -1), 4) : null; var weights1 = joints1 is null ? null : Access(Int(attributes, "WEIGHTS_1", -1), 4);
                    if (new[] { joints0, weights0, joints1, weights1 }.Any(a => a is not null && a.Length != count * 4)) throw new InvalidDataException("Skin joint and weight attributes must match the mesh vertices.");
                    var vertices = new Vertex[count];
                    for (var i = 0; i < count; i++)
                    {
                        var position = new Vector3(positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2]); var normal = normals is null ? Vector3.Zero : new(normals[i * 3], normals[i * 3 + 1], normals[i * 3 + 2]);
                        foreach (var morph in morphs) if (morph.Weight != 0) { if (morph.Position is { } mp) position += new Vector3(mp[i * 3], mp[i * 3 + 1], mp[i * 3 + 2]) * morph.Weight; if (morph.Normal is { } mn) normal += new Vector3(mn[i * 3], mn[i * 3 + 1], mn[i * 3 + 2]) * morph.Weight; }
                        var vertexTransform = matrix; var vertexNormalTransform = normalMatrix;
                        if (jointMatrices is not null)
                        {
                            var blend = new Matrix4x4(); var totalWeight = 0f;
                            void Blend(float[] indices, float[] weights) { for (var j = 0; j < 4; j++) { var at = i * 4 + j; var joint = indices[at]; var weight = weights[at]; if (weight < 0 || joint != MathF.Truncate(joint) || joint < 0 || joint >= jointMatrices.Length) throw new InvalidDataException("Skin joint indices or weights are invalid."); blend += jointMatrices[(int)joint] * weight; totalWeight += weight; } }
                            Blend(joints0!, weights0!); if (joints1 is not null) Blend(joints1, weights1!); if (totalWeight <= 0) throw new InvalidDataException("A skinned vertex has no positive weights.");
                            vertexTransform = blend * (1 / totalWeight); if (!Matrix4x4.Invert(vertexTransform, out var skinInverse)) throw new InvalidDataException("A weighted skin transform is singular."); vertexNormalTransform = Matrix4x4.Transpose(skinInverse);
                        }
                        position = Vector3.Transform(position, vertexTransform); if (!Finite(position) || Math.Max(Math.Abs(position.X), Math.Max(Math.Abs(position.Y), Math.Abs(position.Z))) > 1e10) throw new InvalidDataException("A model position is non-finite or excessive.");
                        Minimum = Vector3.Min(Minimum, position); Maximum = Vector3.Max(Maximum, position); normal = normal.LengthSquared() > 0 ? Vector3.Normalize(Vector3.TransformNormal(normal, vertexNormalTransform)) : Vector3.Zero;
                        var uv = uvs is null ? Vector2.Zero : new Vector2(uvs[i * 2], uvs[i * 2 + 1]); var color = vertexColors is null ? Vector4.One : new(vertexColors[i * colorComponents], vertexColors[i * colorComponents + 1], vertexColors[i * colorComponents + 2], colorComponents == 4 ? vertexColors[i * colorComponents + 3] : 1); vertices[i] = new(position, normal, uv, color);
                    }
                    var materialIndex = Int(primitive, "material", -1); var material = materialIndex >= 0 && materialIndex < materials.Length ? materials[materialIndex] : defaultMaterial;
                    var indices = primitive["indices"] is null ? Enumerable.Range(0, count).ToArray() : Access(Int(primitive, "indices", -1), 1).Select(v => v >= 0 && v < count && v == MathF.Truncate(v) ? (int)v : throw new InvalidDataException("A glTF triangle index is invalid.")).ToArray();
                    var mode = Int(primitive, "mode", 4);
                    void Add(int a, int b, int c) { if (triangles.Count >= 250000) throw new DocumentOperationException("MODEL_LIMIT", "The model exceeds the 250,000-triangle preview budget."); triangles.Add(new(vertices[a], vertices[b], vertices[c], material)); }
                    if (mode == 4) { if (indices.Length % 3 != 0) throw new InvalidDataException("A triangle mesh must contain complete triangles."); for (var i = 0; i < indices.Length; i += 3) Add(indices[i], indices[i + 1], indices[i + 2]); }
                    else if (mode == 5) for (var i = 2; i < indices.Length; i++) { if (i % 2 == 0) Add(indices[i - 2], indices[i - 1], indices[i]); else Add(indices[i - 1], indices[i - 2], indices[i]); }
                    else if (mode == 6) for (var i = 2; i < indices.Length; i++) Add(indices[0], indices[i - 1], indices[i]);
                    else throw new DocumentOperationException("MODEL_PRIMITIVE", "The model uses point or line primitives rather than triangle surfaces.");
                }
            }
            foreach (var child in Array(node, "children")) Visit(IntegerValue(child), matrix, depth + 1); active.Remove(index);
        }
        if (scenes.Count == 0 || sceneIndex < 0 || sceneIndex >= scenes.Count) throw new InvalidDataException("A GLB model requires an existing default scene.");
        foreach (var root in Array(scenes[sceneIndex], "nodes")) Visit(IntegerValue(root), Matrix4x4.Identity, 0);
        if (triangles.Count == 0 || !Finite(Minimum) || !Finite(Maximum)) throw new InvalidDataException("The GLB scene contains no visible triangle geometry.");
    }
    public byte[] RenderPng(int width = 640, int height = 480, double rotationX = 0, double rotationY = 0, double rotationZ = 0, double zoom = 1, CancellationToken cancellationToken = default)
    {
        if (disposed) throw new ObjectDisposedException(nameof(NativeGlbModel)); if (width is < 32 or > 1600 || height is < 32 or > 1600 || !double.IsFinite(zoom) || zoom is < .1 or > 5 || !new[] { rotationX, rotationY, rotationZ }.All(double.IsFinite)) throw new ArgumentException("Choose 32–1600 pixels and a model zoom between 0.1 and 5.");
        var pixels = new SKColor[checked(width * height)]; var depths = Enumerable.Repeat(float.PositiveInfinity, pixels.Length).ToArray(); var extent = Math.Max(Size.X, Math.Max(Size.Y, Size.Z)); if (extent <= 0) extent = 1; var radius = Math.Max(.5f, Size.Length() / extent / 2); var camera = radius / MathF.Sin(MathF.PI / 8); var focal = (float)(height / (2 * Math.Tan(Math.PI / 8)) * zoom); var center = Center;
        var rotation = Matrix4x4.CreateRotationX((float)(rotationX * Math.PI / 180)) * Matrix4x4.CreateRotationY((float)(rotationY * Math.PI / 180)) * Matrix4x4.CreateRotationZ((float)(rotationZ * Math.PI / 180)); var light = Vector3.Normalize(new(.35f, .6f, 1)); var workload = 0L;
        var transformed = triangles.Select(triangle => (Triangle: triangle, A: Vector3.Transform((triangle.A.Position - center) / extent, rotation), B: Vector3.Transform((triangle.B.Position - center) / extent, rotation), C: Vector3.Transform((triangle.C.Position - center) / extent, rotation))).ToArray();
        var ordered = transformed.Where(t => t.Triangle.Material.Alpha != "BLEND").Concat(transformed.Where(t => t.Triangle.Material.Alpha == "BLEND").OrderBy(t => (t.A.Z + t.B.Z + t.C.Z) / 3));
        foreach (var transformedTriangle in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested(); var triangle = transformedTriangle.Triangle; var material = triangle.Material; var positions = new[] { transformedTriangle.A, transformedTriangle.B, transformedTriangle.C }; var vertices = new[] { triangle.A, triangle.B, triangle.C }; var depth = positions.Select(p => camera - p.Z).ToArray(); if (depth.Any(z => z < .01f)) continue;
            var screen = positions.Select((p, i) => new Vector2(width / 2f + p.X / depth[i] * focal, height / 2f - p.Y / depth[i] * focal)).ToArray(); var area = Edge(screen[0], screen[1], screen[2]); if (Math.Abs(area) < .00001f || !material.DoubleSided && area >= 0) continue;
            var minX = Math.Clamp((int)Math.Floor(screen.Min(p => p.X)), 0, width - 1); var maxX = Math.Clamp((int)Math.Ceiling(screen.Max(p => p.X)), 0, width - 1); var minY = Math.Clamp((int)Math.Floor(screen.Min(p => p.Y)), 0, height - 1); var maxY = Math.Clamp((int)Math.Ceiling(screen.Max(p => p.Y)), 0, height - 1);
            workload += (long)(maxX - minX + 1) * (maxY - minY + 1); if (workload > 150_000_000) throw new DocumentOperationException("MODEL_RENDER_LIMIT", "This view exceeds the native raster work budget; reduce preview resolution or model complexity.");
            var faceNormal = Vector3.Normalize(Vector3.Cross(positions[1] - positions[0], positions[2] - positions[0])); if (!Finite(faceNormal)) continue;
            for (var y = minY; y <= maxY; y++) for (var x = minX; x <= maxX; x++)
            {
                var point = new Vector2(x + .5f, y + .5f); var a = Edge(screen[1], screen[2], point) / area; var b = Edge(screen[2], screen[0], point) / area; var c = 1 - a - b; if (a < 0 || b < 0 || c < 0) continue;
                var reciprocal = a / depth[0] + b / depth[1] + c / depth[2]; var z = 1 / reciprocal; var offset = y * width + x; if (z >= depths[offset]) continue; a = a / depth[0] / reciprocal; b = b / depth[1] / reciprocal; c = 1 - a - b;
                var color = material.Color * (vertices[0].Color * a + vertices[1].Color * b + vertices[2].Color * c);
                if (material.Texture >= 0 && material.Texture < textures.Count && textures[material.Texture] is { } texture)
                {
                    var uv = (vertices[0].Uv * a + vertices[1].Uv * b + vertices[2].Uv * c) * material.Scale; var cos = MathF.Cos(material.Rotation); var sin = MathF.Sin(material.Rotation); uv = new(uv.X * cos - uv.Y * sin, uv.X * sin + uv.Y * cos); uv += material.Offset;
                    var texel = texture.Bitmap.GetPixel(Math.Clamp((int)(Wrap(uv.X, texture.WrapS) * texture.Bitmap.Width), 0, texture.Bitmap.Width - 1), Math.Clamp((int)(Wrap(uv.Y, texture.WrapT) * texture.Bitmap.Height), 0, texture.Bitmap.Height - 1)); color *= new Vector4(texel.Red, texel.Green, texel.Blue, texel.Alpha) / 255;
                }
                if (material.Alpha == "MASK" && color.W < material.Cutoff) continue; if (material.Alpha != "BLEND") color.W = 1;
                var normal = vertices[0].Normal * a + vertices[1].Normal * b + vertices[2].Normal * c; normal = normal.LengthSquared() < .00001f ? faceNormal : Vector3.Normalize(Vector3.TransformNormal(normal, rotation)); if (material.DoubleSided && normal.Z < 0) normal = -normal;
                var illumination = material.Unlit ? 1 : .28f + .72f * Math.Max(0, Vector3.Dot(normal, light)); color.X *= illumination; color.Y *= illumination; color.Z *= illumination;
                var alpha = Math.Clamp(color.W, 0, 1); var old = pixels[offset]; var oldAlpha = old.Alpha / 255f; var nextAlpha = alpha + oldAlpha * (1 - alpha);
                byte Mix(float value, byte previous) => nextAlpha <= 0 ? (byte)0 : (byte)Math.Clamp((value * alpha + previous / 255f * oldAlpha * (1 - alpha)) / nextAlpha * 255, 0, 255);
                pixels[offset] = new(Mix(color.X, old.Red), Mix(color.Y, old.Green), Mix(color.Z, old.Blue), (byte)(nextAlpha * 255)); if (material.Alpha != "BLEND") depths[offset] = z;
            }
        }
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul)); bitmap.Pixels = pixels; using var image = SKImage.FromBitmap(bitmap); using var encoded = image.Encode(SKEncodedImageFormat.Png, 95); return encoded.ToArray();
    }
    private static float Edge(Vector2 a, Vector2 b, Vector2 p) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
    private static float Wrap(float value, int wrap) => wrap switch { 33071 => Math.Clamp(value, 0, 1), 33648 => 1 - Math.Abs(value - MathF.Floor(value / 2) * 2 - 1), _ => value - MathF.Floor(value) };
    private static Matrix4x4 Transform(JsonObject node)
    {
        if (node["matrix"] is JsonArray { Count: 16 } matrix) { var values = matrix.Select(n => FloatValue(n)).ToArray(); return new(values[0], values[1], values[2], values[3], values[4], values[5], values[6], values[7], values[8], values[9], values[10], values[11], values[12], values[13], values[14], values[15]); }
        var translation = Vec3(node["translation"], Vector3.Zero); var scale = Vec3(node["scale"], Vector3.One); var rotation = Vec4(node["rotation"], new(0, 0, 0, 1)); var quaternion = new Quaternion(rotation.X, rotation.Y, rotation.Z, rotation.W); if (quaternion.LengthSquared() < .0000001f) throw new InvalidDataException("A model quaternion has zero length.");
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(quaternion)) * Matrix4x4.CreateTranslation(translation);
    }
    private static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    private static JsonArray Array(JsonNode? node, string name) => node?[name] as JsonArray ?? [];
    private static int Int(JsonNode? node, string name, int fallback = 0) => node?[name] is null ? fallback : int.TryParse(node[name]!.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : throw new InvalidDataException("A glTF integer is invalid: " + name);
    private static float Float(JsonNode? node, string name, float fallback = 0) => node?[name] is null ? fallback : FloatValue(node[name]);
    private static int IntegerValue(JsonNode? node) => int.TryParse(node?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : throw new InvalidDataException("A glTF index is not an integer.");
    private static float FloatValue(JsonNode? node) => float.TryParse(node?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value : throw new InvalidDataException("A glTF scalar is non-finite or invalid.");
    private static bool Bool(JsonNode? node, string name) => node?[name]?.ToString() == "true";
    private static Vector2 Vec2(JsonNode? node, Vector2 fallback) => node is JsonArray { Count: 2 } a ? new(FloatValue(a[0]), FloatValue(a[1])) : fallback;
    private static Vector3 Vec3(JsonNode? node, Vector3 fallback) => node is JsonArray { Count: 3 } a ? new(FloatValue(a[0]), FloatValue(a[1]), FloatValue(a[2])) : fallback;
    private static Vector4 Vec4(JsonNode? node, Vector4 fallback) => node is JsonArray { Count: 4 } a ? new(FloatValue(a[0]), FloatValue(a[1]), FloatValue(a[2]), FloatValue(a[3])) : fallback;
    public void Dispose() { if (disposed) return; disposed = true; foreach (var texture in textures) texture?.Bitmap.Dispose(); textures.Clear(); triangles.Clear(); }
}
