using System;
using System.Collections.Generic;
using System.Linq;
using SFS.Builds;
using SFS.Career;
using SFS.Variables;
using SFS.World;
using Sirenix.OdinInspector;
using UnityEngine;
using UV;

namespace SFS.Parts.Modules
{
    [HideMonoScript]
    public class PipeMesh : BaseMesh, I_InitializePartModule
    {
        [Required] public PipeData pipeData;
        [BoxGroup("material", false)] public Textures textures;
        [BoxGroup("material", false), Space] public Colors colors;
        [FoldoutGroup("Specific")] public bool leftCover, centerCover, rightCover, separatorRing, smoothShading, engineGlowMaterial;
        
        // Setup
        int I_InitializePartModule.Priority => 0;
        void I_InitializePartModule.Initialize()
        {
            if (textures.widthMode == Textures.WidthMode.Composed)
                textures.width.OnChange += GenerateMesh;
            
            pipeData.onChange += GenerateMesh;
            pipeData.SubscribeToComposedDepth(GenerateMesh);

            initialized = true;
            GenerateMesh();
        }
        

        // Mesh generation
        bool initialized;

        // Reused scratch buffers, reset at the start of each GenerateMesh, to avoid per-rebuild alloc
        readonly UV_Splittable[] uv_Channels = new UV_Splittable[3];
        readonly List<StartEnd_UV>[] uv_Elements = new List<StartEnd_UV>[3];
        readonly Splittable[] splittables = new Splittable[5];
        readonly List<Line> slopeShading = new List<Line>();
        readonly MeshData data = new MeshData();

        public override void GenerateMesh()
        {
            bool testScene = GameManager.main == null && BuildManager.main == null && HubManager.main == null;

            if (!initialized && Application.isPlaying && !testScene) // Prevents repeated generations on startup
                return;

            if (DeferGeneration())
                return;

            if (!Application.isPlaying || testScene)
                pipeData.Output();

            // Mesh
            Points_Splittable points = new Points_Splittable(pipeData.pipe.points);
            //
            List<StartEnd_UV>[] uv_Output = Get_UV_Channels(pipeData.pipe);
            for (int i = 0; i < uv_Channels.Length; i++)
                uv_Channels[i] = new UV_Splittable(uv_Output[i]);
            Color_Splittable color_Channel = new Color_Splittable(colors.GetOutput());

            // Splitting
            splittables[0] = points;
            splittables[1] = uv_Channels[0];
            splittables[2] = uv_Channels[1];
            splittables[3] = uv_Channels[2];
            splittables[4] = color_Channel;
            Splittable.Split(points.GetSegment(), splittables);

            // Split replaces each channel's list, so the element lists are only read back out afterwards
            for (int i = 0; i < uv_Channels.Length; i++)
                uv_Elements[i] = uv_Channels[i].element;

            // Generates quads
            data.Clear();
            GetSlopeShading(points.elements, slopeShading);
            GetMeshQuads(points.elements, uv_Elements, color_Channel.element, slopeShading, data);

            // Same flip the color textures use, so the metallic gradient faces the light
            skinLightFlip = Vector2.Angle(transform.TransformVector(Vector2.left), GetLightDirection()) > 90? 1 : 0;

            (float shaderBaseDepth, float shaderDepthMultiplier) = GetShaderDepth(pipeData.BaseDepth, pipeData.depthMultiplier);
            data.CutAtDepthLimits(shaderBaseDepth, shaderDepthMultiplier);

            // Generates mesh
            ApplyMeshData(data.vertices, GetQuadIndices(data.vertices.Count), data.UVs, data.colors, data.shading, data.depths, pipeData.BaseDepth, pipeData.depthMultiplier, data.textures, MeshTopology.Quads);
        }
        static readonly float[] NoM = { 1, 1, 1, 1 }; // Used instead of M by fixed width textures
        void GetMeshQuads(List<PipePoint> points, List<StartEnd_UV>[] vertical_UVs, Color_Channel color_Channel, List<Line> slopeShading, MeshData data)
        {
            // Loops trough each point 
            for (int quadIndex = 0; quadIndex < points.Count - 1; quadIndex++)
            {
                PipePoint point_A = points[quadIndex];
                PipePoint point_B = points[quadIndex + 1];
                float width_A = point_A.width.magnitude;
                float width_B = point_B.width.magnitude;
                
                // Vertices
                data.vertices.Add(point_A.GetPosition(point_A.cutLeft * 2 - 1));
                data.vertices.Add(point_B.GetPosition(point_B.cutLeft * 2 - 1));
                data.vertices.Add(point_B.GetPosition(point_B.cutRight * 2 - 1));
                data.vertices.Add(point_A.GetPosition(point_A.cutRight * 2 - 1));

                // M for uv  // Needs to calculate it without cutting
                float[] M = UV_Utility.GetQuadM(point_A.GetPosition(-1), point_B.GetPosition(-1), point_B.GetPosition(1), point_A.GetPosition(1));

                // Calculates UVs for each channel
                for (int uv_Index = 0; uv_Index < vertical_UVs.Length; uv_Index++)
                {
                    // Calculates UV and applies M at the end
                    StartEnd_UV tex = vertical_UVs[uv_Index][quadIndex];
                    if (!tex.data.metalTexture)
                    {
                        if (leftCover && uv_Index == 0)
                            tex.texture_UV.end.x = Mathf.Lerp(tex.texture_UV.start.x, tex.texture_UV.end.x, 0.05f);
                        
                        if (centerCover && uv_Index == 0)
                        {
                            float start = Mathf.Lerp(tex.texture_UV.start.x, tex.texture_UV.end.x, 0.4f);
                            float end = Mathf.Lerp(tex.texture_UV.start.x, tex.texture_UV.end.x, 0.6f);
                            tex.texture_UV.start.x = start;
                            tex.texture_UV.end.x = end;
                        }
                        
                        if (rightCover && uv_Index == 0)
                            tex.texture_UV.start.x = Mathf.Lerp(tex.texture_UV.start.x, tex.texture_UV.end.x, 0.95f);   
                    }
                    
                    if (separatorRing && uv_Index == 0)
                        tex.texture_UV.end.y = tex.texture_UV.start.y;
                    
                    float leftBottom = tex.data.fixedWidth? ((point_A.cutLeft - 0.5f) * point_A.width.magnitude / tex.fixedWidthValue + 0.5f) : point_A.cutLeft;
                    float leftTop = tex.data.fixedWidth? ((point_B.cutLeft - 0.5f) * point_B.width.magnitude / tex.fixedWidthValue + 0.5f) : point_B.cutLeft;
                    float rightTop = tex.data.fixedWidth? ((point_B.cutRight - 0.5f) * point_B.width.magnitude / tex.fixedWidthValue + 0.5f) : point_B.cutRight;
                    float rightBottom = tex.data.fixedWidth? ((point_A.cutRight - 0.5f) * point_A.width.magnitude / tex.fixedWidthValue + 0.5f) : point_A.cutRight;
                   
                    Line2 texture_UV = tex.texture_UV;
                    Line vertical = tex.vertical_UV;
                    float[] m = tex.data.fixedWidth? NoM : M;

                    List<Vector3> channel = data.UVs[uv_Index];
                    channel.Add(texture_UV.LerpUnclamped(leftBottom, vertical.start).ToVector3(1) * m[0]);
                    channel.Add(texture_UV.LerpUnclamped(leftTop, vertical.end).ToVector3(1) * m[1]);
                    channel.Add(texture_UV.LerpUnclamped(rightTop, vertical.end).ToVector3(1) * m[2]);
                    channel.Add(texture_UV.LerpUnclamped(rightBottom, vertical.start).ToVector3(1) * m[3]);
                }

                // Colors
                StartEnd_Color quad = color_Channel.elements[quadIndex];
                data.colors.Add(quad.color_Edge.start);
                data.colors.Add(quad.color_Edge.end);
                data.colors.Add(quad.color_Edge.end);
                data.colors.Add(quad.color_Edge.start);

                // Shading
                Line s = slopeShading[quadIndex];
                data.shading.Add(new Vector3(s.start, 0, 1f) * M[0]);
                data.shading.Add(new Vector3(s.end, 0, 1f) * M[1]);
                data.shading.Add(new Vector3(s.end, 0, 1f) * M[2]);
                data.shading.Add(new Vector3(s.start, 0, 1f) * M[3]);

                // Depths // (uv position, point width, m offset)
                data.depths.Add(new Vector3(point_A.cutLeft, width_A, 1f) * M[0]);
                data.depths.Add(new Vector3(point_B.cutLeft, width_B, 1f) * M[1]);
                data.depths.Add(new Vector3(point_B.cutRight, width_B, 1f) * M[2]);
                data.depths.Add(new Vector3(point_A.cutRight, width_A, 1f) * M[3]);

                data.textures.Add(new PartTex { color = vertical_UVs[0][quadIndex].texture, shape = vertical_UVs[1][quadIndex].texture, shadow = vertical_UVs[2][quadIndex].texture });

                // Vertex depth is linear per triangle: split at the bulge peak, and into rows where the projective bulge curves
                bool split = point_A.cutLeft < 0.5f && point_A.cutRight > 0.5f && point_B.cutLeft < 0.5f && point_B.cutRight > 0.5f;
                data.SubdivideLastQuad(split, Mathf.Max(width_A, width_B) * 0.002f);
            }
        }

        // Generates indices for quads // Always the identity sequence, so it's only rebuilt when the quad count changes
        int[] quadIndices = new int[0];
        int[] GetQuadIndices(int vertexCount)
        {
            int length = vertexCount;

            if (quadIndices.Length != length)
            {
                quadIndices = new int[length];

                for (int i = 0; i < length; i++)
                    quadIndices[i] = i;
            }

            return quadIndices;
        }

        // Used by skin module
        [HideInInspector] public Event_Local onSetColorTexture;
        SkinColor skinColorA = SkinColor.White, skinColorB = SkinColor.DarkGray;
        bool skinTint;
        float skinLightFlip;
        public SkinColor SkinColorA => skinColorA;
        public SkinColor SkinColorB => skinColorB;
        public bool SkinTint => skinTint;

        public void SetColorTexture(ColorTexture colorTexture)
        {
            SkinLegacy.Resolve(colorTexture, null, null, out ColorTexture resolved, out SkinColor a, out SkinColor b);
            SetSkin(resolved, a, b);
        }
        public void SetSkin(ColorTexture colorTexture, SkinColor colorA, SkinColor colorB)
        {
            bool tint = colorTexture != null && colorTexture.Tintable;
            bool textureChanged = textures.texture.colorTexture != colorTexture;
            bool colorsChanged = skinTint != tint || !skinColorA.Equals(colorA) || !skinColorB.Equals(colorB);

            if (!textureChanged && !colorsChanged)
                return;

            textures.texture.colorTexture = colorTexture;
            skinTint = tint;
            skinColorA = colorA;
            skinColorB = colorB;

            if (textureChanged)
            {
                GenerateMesh();
                onSetColorTexture?.Invoke();
            }
            else
                RefreshPropertyBlocks();
        }
        protected override void SetCustomProperties(MaterialPropertyBlock block)
        {
            block.SetFloat(SkinRendering.SkinTint, skinTint? 1 : 0);

            if (!skinTint)
                return;

            block.SetColor(SkinRendering.SkinColorA, skinColorA.Color);
            block.SetColor(SkinRendering.SkinColorB, skinColorB.Color);
            block.SetVector(SkinRendering.SkinParams, new Vector4(skinColorA.metallic? 1 : 0, skinColorA.smoothness, skinColorB.metallic? 1 : 0, skinColorB.smoothness));
            block.SetFloat(SkinRendering.SkinLightFlip, skinLightFlip);
        }
        public void SetShapeTexture(ShapeTexture shapeTexture)
        {
            if (textures.texture.shapeTexture == shapeTexture)
                return;

            textures.texture.shapeTexture = shapeTexture;
            GenerateMesh();
        }

        // Get
        List<StartEnd_UV>[] Get_UV_Channels(Pipe shape) => textures.GetOutput(shape, transform, GetLightDirection());
        Vector2 GetLightDirection()
        {
            Vector2 a = new Vector2(-1 * pipeData.depthMultiplier, 1);
            
            if (GameManager.main != null && transform.root.childCount > 0 && transform.root.GetChild(0).name == "Parts Holder")
                return transform.root.GetChild(0).TransformDirection(a);

            return a;
        }
        
        readonly List<float> shade = new List<float>();
        void GetSlopeShading(List<PipePoint> points, List<Line> lines)
        {
            shade.Clear();
            for (int i = 0; i < points.Count - 1; i++)
                shade.Add(GetSlopeShade(points[i], points[i + 1]));

            lines.Clear();
            for (int i = 0; i < points.Count - 1; i++)
            {
                float start = shade[smoothShading && i > 0? i - 1 : i];
                float end = shade[i];
                lines.Add(new Line(start, end));
            }
        }
        float GetSlopeShade(PipePoint point_A, PipePoint point_B)
        {
            float slope = Mathf.Clamp((point_B.width.magnitude - point_A.width.magnitude) / (point_B.height - point_A.height), -0.8f, 0.8f);

            if (Vector2.Angle(transform.TransformVector(Vector2.up), new Vector2(-1, 1)) < 90)
                slope = -slope;

            float shade = slope * 0.2f * pipeData.depthMultiplier;
            return shade;
        }
    }

    // Input data
    [Serializable, InlineProperty, HideLabel]
    public class Textures
    {
        public Mode textureMode;
        [ShowIf("textureMode", Mode.Single)] public TextureSelector texture;
        [ShowIf("textureMode", Mode.Multiple)] public TextureKey[] textures;
        [Space]
        public WidthMode widthMode;
        [ShowIf("widthMode", WidthMode.Composed)] public Composed_Float width;


        public List<StartEnd_UV>[] GetOutput(Pipe shape, Transform meshHolder, Vector2 lightDirection)
        {
            float shapeWidth = GetShapeWidth(shape);

            if (textureMode == Mode.Single)
            {
                Line segment = new Line(0, shape.points.Last().height);
                return new []
                {
                    texture.colorTexture.Get_UV(shape, segment, shapeWidth, meshHolder, lightDirection),
                    texture.shapeTexture.Get_UV(shape, segment, shapeWidth, meshHolder, lightDirection),
                    texture.shapeTexture.shadowTex.Get_UV(shape, segment, shapeWidth, meshHolder, lightDirection)
                };
            }
            else
            {
                List<StartEnd_UV>[] output = { new List<StartEnd_UV>(), new List<StartEnd_UV>(), new List<StartEnd_UV>() };

                for (int i = 0; i < textures.Length; i++)
                {
                    Line segment = new Line(ConvertHeight(i > 0? textures[i - 1].height : 0), ConvertHeight(textures[i].height));
                    float ConvertHeight(float height) => height >= 0? height : shape.points.Last().height + height;
                    
                    output[0].AddRange(textures[i].texture.colorTexture.Get_UV(shape, segment, shapeWidth, meshHolder, lightDirection));
                    output[1].AddRange(textures[i].texture.shapeTexture.Get_UV(shape, segment, shapeWidth, meshHolder, lightDirection));
                    output[2].AddRange(textures[i].texture.shapeTexture.shadowTex.Get_UV(shape, segment, shapeWidth, meshHolder, lightDirection));
                }

                return output;
            }
        }

        public float GetShapeWidth(Pipe shape)
        {
            if (widthMode == WidthMode.Standard)
            {
                float width_a = shape.points.First().width.magnitude;
                float width_b = shape.points.Last().width.magnitude;

                float average = (width_a + width_b) * 0.5f;
                float max = Mathf.Max(width_a, width_b);
                return (average + max) * 0.5f;
            }

            if (widthMode == WidthMode.Composed)
                return width.Value;

            throw new Exception("Width mode is not supported: " + widthMode);
        }

        [Serializable, HideLabel]
        public class TextureKey
        {
            public TextureSelector texture;
            public float height;
        }

        [Serializable, HideLabel, InlineProperty]
        public class TextureSelector
        {
            [Required] public ColorTexture colorTexture;
            [Required] public ShapeTexture shapeTexture;
        }

        public enum WidthMode
        {
            Standard,
            Composed,
        }
    }
    //
    [Serializable, InlineProperty, HideLabel]
    public class Colors
    {
        [LabelText("Color Mode")] public Mode mode;
        [ShowIf("mode", Mode.Single)] public ColorSelector color;
        [ShowIf("mode", Mode.Multiple)] public ColorKey[] colors;

        public Color_Channel GetOutput()
        {
            if (mode == Mode.Single)
            {
                Color c = color.GetColor();
                return new Color_Channel(new List<StartEnd_Color>() { new StartEnd_Color(new Color2(c, c), new Line(0, 0)) });
            }
            
            Color_Channel output = new Color_Channel(new List<StartEnd_Color>());

            for (int index = 0; index < colors.Length; index++)
            {
                ColorKey key = colors[index];
                Color c = key.color.GetColor();
                Color2 _c = new Color2(key.gradient && index > 0? colors[index - 1].color.GetColor() : c, c);
                Line cut = new Line(index == 0 ? 0 : colors[index - 1].height, key.height);
                
                output.elements.Add(new StartEnd_Color(_c, cut));
            }

            return output;
        }

        [Serializable]
        public class ColorKey
        {
            public ColorSelector color;
            public float height;
            public bool gradient;
        }

        [Serializable, InlineProperty]
        public class ColorSelector
        {
            [HorizontalGroup, HideLabel] public Type type;
            [HorizontalGroup, HideLabel, ShowIf("type", Type.Local)] public Color colorBasic = Color.white;
            [HorizontalGroup, HideLabel, ShowIf("type", Type.Module), Required] public ColorModule colorModule;
            
            public Color GetColor() => type == Type.Local ? colorBasic : colorModule.GetColor();

            public enum Type
            {
                Local,
                Module,
            }
        }
    }
    //
    public enum Mode
    {
        Single,
        Multiple,
    }
    
    // Process data
    public abstract class Splittable
    {
        // Function
        public static void Split(Line segment, params Splittable[] A)
        {
            float[] splits = GetSplits(segment, A);

            foreach (Splittable a in A)
                a.Split(splits);
        }
        static float[] GetSplits(Line cut, Splittable[] A)
        {
            List<float> splits = new List<float>();

            foreach (Splittable a in A)
                foreach (float split in a.GetSplits())
                    if (split >= cut.start && split <= cut.end)
                        if (!splits.Contains(split))
                            splits.Add(split);

            splits.Sort();
            return splits.ToArray();
        }

        // Abstract
        protected abstract float[] GetSplits();
        protected abstract void Split(float[] splits);
    }
    public class Points_Splittable : Splittable
    {
        public List<PipePoint> elements;
        public Points_Splittable(List<PipePoint> elements) => this.elements = elements;

        public Line GetSegment()
        {
            return new Line(0, elements.Last().height);
        }

        // Implementation
        protected override float[] GetSplits()
        {
            return elements.Select(x => x.height).ToArray();
        }
        protected override void Split(float[] splits)
        {
            if (elements.Count == 0)
                return;

            List<PipePoint> output = new List<PipePoint>();

            // Creates cut elements
            int elementIndex = 0;
            foreach (float split in splits)
            {
                if (split >= elements[elementIndex + 1].height && elementIndex < elements.Count - 2)
                    elementIndex++;

                // Cuts segment
                PipePoint lastElement = elements[elementIndex];
                PipePoint nextElement = elements[elementIndex + 1];
                output.Add(PipePoint.LerpByHeight(lastElement, nextElement, split));
            }

            elements = output;
        }
    }
    public class UV_Splittable : Splittable
    {
        public List<StartEnd_UV> element;
        public UV_Splittable(List<StartEnd_UV> element) => this.element = element;

        // Implementation
        protected override float[] GetSplits()
        {
            if (element.Count == 0)
                return new float[0];

            List<float> heights = new List<float>() { element[0].height.start };
            
            heights.AddRange(element.Select(uv => uv.height.end));

            return heights.ToArray();
        }
        protected override void Split(float[] splits)
        {
            if (element.Count == 0)
                return;

            List<StartEnd_UV> output = new List<StartEnd_UV>();

            // Creates cut elements
            int elementIndex = 0;
            for (int splitIndex = 0; splitIndex < splits.Length - 1; splitIndex++)
            {
                if (splits[splitIndex] >= element[elementIndex].height.end && elementIndex < element.Count - 1)
                    elementIndex++;

                // Cuts segment
                Line cut = new Line(splits[splitIndex], splits[splitIndex + 1]);
                output.Add(element[elementIndex].Cut(cut));
            }

            element = output;
        }
    }
    public class Color_Splittable : Splittable
    {
        public Color_Channel element;
        public Color_Splittable(Color_Channel element) => this.element = element;

        // Implementation
        protected override float[] GetSplits()
        {
            if (element.elements.Count == 0)
                return new float[0];

            List<float> heights = new List<float>() { element.elements[0].height.start };
            
            heights.AddRange(element.elements.Select(UV => UV.height.end));

            return heights.ToArray();
        }
        protected override void Split(float[] splits)
        {
            if (element.elements.Count == 0)
                return;

            List<StartEnd_Color> output = new List<StartEnd_Color>();

            // Creates cut elements
            int elementIndex = 0;
            for (int splitIndex = 0; splitIndex < splits.Length - 1; splitIndex++)
            {
                if (splits[splitIndex] >= element.elements[elementIndex].height.end && elementIndex < element.elements.Count - 1)
                    elementIndex++;

                // Cuts segment
                Line cut = new Line(splits[splitIndex], splits[splitIndex + 1]);
                output.Add(element.elements[elementIndex].Cut(cut));
            }

            element.elements = output;
        }
    }
    //
    public class MeshData
    {
        public List<Vector3> vertices = new List<Vector3>();
        public List<Vector3>[] UVs = { new List<Vector3>(), new List<Vector3>(), new List<Vector3>() };
        public List<Color> colors = new List<Color>();
        public List<Vector3> shading = new List<Vector3>();
        public List<Vector3> depths = new List<Vector3>();
        public List<PartTex> textures = new List<PartTex>();

        // Keeps the backing arrays so a re-generation of the same mesh doesn't allocate
        public void Clear()
        {
            vertices.Clear();

            foreach (List<Vector3> uv in UVs)
                uv.Clear();

            colors.Clear();
            shading.Clear();
            depths.Clear();
            textures.Clear();
        }

        // Rebuilds the last quad (A left, B left, B right, A right) as rows from A to B, optionally split at the depth center line (x = 0.5)
        // Every new vertex is sampled from the quad's own two triangles and pieces are cut along their diagonal, so all channels interpolate exactly as before
        public void SubdivideLastQuad(bool split, float tolerance)
        {
            const int maxRows = 16;
            int start = vertices.Count - 4;
            Corner AL = Read(start), BL = Read(start + 1), BR = Read(start + 2), AR = Read(start + 3);
            Vector2 p0 = AL.position, p1 = BL.position, p2 = BR.position, p3 = AR.position;

            Vector2 diagonal = p2 - p0;
            float sideB = Cross(diagonal, p1 - p0), sideA = Cross(diagonal, p3 - p0);
            if (Mathf.Abs(sideB) < 1e-9f || Mathf.Abs(sideA) < 1e-9f)
                return;

            // Fewest rows within tolerance: doubles to bracket it, then halves the bracket
            int rows = 1;
            if (GetError(1) > tolerance)
            {
                int low = 1, high = 2;
                while (high < maxRows && GetError(high) > tolerance)
                {
                    low = high;
                    high = Mathf.Min(high * 2, maxRows);
                }
                if (high == maxRows && GetError(maxRows) > tolerance)
                    low = maxRows - 1;
                while (high - low > 1)
                {
                    int mid = (low + high) / 2;
                    if (GetError(mid) > tolerance)
                        low = mid;
                    else
                        high = mid;
                }
                rows = high;
            }

            if (rows == 1 && !split)
                return;

            PartTex texture = textures[textures.Count - 1];
            RemoveLast(4);
            textures.RemoveAt(textures.Count - 1);

            for (int row = 0; row < rows; row++)
            {
                float t0 = (float)row / rows, t1 = (float)(row + 1) / rows;
                Vector2 L0 = Vector2.Lerp(p0, p1, t0), L1 = Vector2.Lerp(p0, p1, t1), R1 = Vector2.Lerp(p3, p2, t1), R0 = Vector2.Lerp(p3, p2, t0);

                if (!split)
                {
                    AddPiece(L0, L1, R1, R0);
                    continue;
                }

                Vector2 C0 = Center(L0, R0), C1 = Center(L1, R1);
                AddPiece(L0, L1, C1, C0);
                AddPiece(C0, C1, R1, R0);
            }

            // Largest gap between the shader's bulge and its linear interpolation, checked at the middle of every piece
            float GetError(int rowCount)
            {
                float error = 0;
                for (int row = 0; row < rowCount; row++)
                {
                    float t0 = (float)row / rowCount, t1 = (float)(row + 1) / rowCount;
                    Vector2 L0 = Vector2.Lerp(p0, p1, t0), L1 = Vector2.Lerp(p0, p1, t1), R1 = Vector2.Lerp(p3, p2, t1), R0 = Vector2.Lerp(p3, p2, t0);

                    if (split)
                    {
                        Vector2 C0 = Center(L0, R0), C1 = Center(L1, R1);
                        error = Mathf.Max(error, PieceError(L0, L1, C1, C0), PieceError(C0, C1, R1, R0));
                    }
                    else
                        error = Mathf.Max(error, PieceError(L0, L1, R1, R0));
                }
                return error;
            }
            float PieceError(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
            {
                float linear = (Bulge(a) + Bulge(b) + Bulge(c) + Bulge(d)) / 4;
                return Mathf.Abs(Bulge((a + b + c + d) / 4) - linear);
            }
            float Bulge(Vector2 p)
            {
                Vector3 depth = SampleDepth(p);
                return (1 - Mathf.Abs(depth.x / depth.z * 2 - 1)) * depth.y / depth.z;
            }
            Vector2 Center(Vector2 l, Vector2 r)
            {
                Vector3 dl = SampleDepth(l), dr = SampleDepth(r);
                float f = (0.5f * dl.z - dl.x) / (dr.x - dl.x - 0.5f * (dr.z - dl.z));
                return Vector2.Lerp(l, r, f);
            }
            // Same triangles as the quad topology: (A left, B left, B right) and (A left, B right, A right)
            bool Weights(Vector2 p, out float wa, out float wb, out float wc)
            {
                bool first = Cross(diagonal, p - p0) * sideB >= 0;
                Vector2 b = first? p1 : p2, c = first? p2 : p3;
                float area = Cross(b - p0, c - p0);
                wb = Cross(p - p0, c - p0) / area;
                wc = Cross(b - p0, p - p0) / area;
                wa = 1 - wb - wc;
                return first;
            }
            Vector3 SampleDepth(Vector2 p)
            {
                bool first = Weights(p, out float wa, out float wb, out float wc);
                return AL.depth * wa + (first? BL.depth : BR.depth) * wb + (first? BR.depth : AR.depth) * wc;
            }
            Corner Sample(Vector2 p)
            {
                bool first = Weights(p, out float wa, out float wb, out float wc);
                return Corner.Weighted(AL, first? BL : BR, first? BR : AR, wa, wb, wc);
            }
            void AddPiece(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
            {
                int countOne = 0, countTwo = 0;
                float epsilon = 1e-7f * diagonal.sqrMagnitude;

                Edge(a, b);
                Edge(b, c);
                Edge(c, d);
                Edge(d, a);

                AddPolygon(sideOne, countOne);
                AddPolygon(sideTwo, countTwo);

                void Edge(Vector2 from, Vector2 to)
                {
                    float dFrom = Cross(diagonal, from - p0) * sideB, dTo = Cross(diagonal, to - p0) * sideB;

                    if (dFrom >= -epsilon) sideOne[countOne++] = from;
                    if (dFrom <= epsilon) sideTwo[countTwo++] = from;

                    if ((dFrom > epsilon && dTo < -epsilon) || (dFrom < -epsilon && dTo > epsilon))
                    {
                        Vector2 cut = Vector2.Lerp(from, to, dFrom / (dFrom - dTo));
                        sideOne[countOne++] = cut;
                        sideTwo[countTwo++] = cut;
                    }
                }
            }
            void AddPolygon(Vector2[] polygon, int count)
            {
                if (count < 3)
                    return;

                if (count == 4)
                {
                    Write(Sample(polygon[0]), Sample(polygon[1]), Sample(polygon[2]), Sample(polygon[3]));
                    return;
                }

                Corner first = Sample(polygon[0]);
                for (int i = 1; i + 1 < count; i++)
                {
                    Corner c = Sample(polygon[i + 1]);
                    Write(first, Sample(polygon[i]), c, c);
                }
            }
            void Write(Corner a, Corner b, Corner c, Corner d)
            {
                a.Add(this); b.Add(this); c.Add(this); d.Add(this);
                textures.Add(texture);
            }
        }

        // Cuts the triangles where the shader's depth crosses 0 or 1, so its per vertex clamp matches a per pixel clamp
        public void CutAtDepthLimits(float baseDepth, float multiplier)
        {
            bool outside = false;
            foreach (Vector3 depth in depths)
            {
                float d = Depth(depth);
                outside |= d < 0 || d > 1;
            }
            if (!outside)
                return;

            int quadCount = vertices.Count / 4;
            Corner[] corners = new Corner[quadCount * 4];
            for (int i = 0; i < corners.Length; i++)
                corners[i] = Read(i);
            PartTex[] quadTextures = textures.ToArray();
            Clear();

            List<Corner> triangle = new List<Corner>(3), below = new List<Corner>(), above = new List<Corner>(), under = new List<Corner>(), inside = new List<Corner>();
            PartTex texture = default;
            for (int quad = 0; quad < quadCount; quad++)
            {
                Corner q0 = corners[quad * 4], q1 = corners[quad * 4 + 1], q2 = corners[quad * 4 + 2], q3 = corners[quad * 4 + 3];
                texture = quadTextures[quad];

                if (!Crosses(1) && !Crosses(0))
                {
                    Write(q0, q1, q2, q3);
                    continue;
                }

                CutTriangle(q0, q1, q2);
                if (q2.position != q3.position)
                    CutTriangle(q0, q2, q3);

                bool Crosses(float limit)
                {
                    float d0 = Depth(q0.depth), d1 = Depth(q1.depth), d2 = Depth(q2.depth), d3 = Depth(q3.depth);
                    return Mathf.Min(Mathf.Min(d0, d1), Mathf.Min(d2, d3)) < limit && Mathf.Max(Mathf.Max(d0, d1), Mathf.Max(d2, d3)) > limit;
                }
            }

            float Depth(Vector3 depth) => baseDepth + (1 - Mathf.Abs(depth.x / depth.z * 2 - 1)) * (depth.y / depth.z) * multiplier;

            void CutTriangle(Corner a, Corner b, Corner c)
            {
                triangle.Clear();
                triangle.Add(a);
                triangle.Add(b);
                triangle.Add(c);

                Split(triangle, 1, below, above);
                Split(below, 0, under, inside);

                AddPolygon(above);
                AddPolygon(inside);
                AddPolygon(under);
            }
            void Split(List<Corner> polygon, float limit, List<Corner> low, List<Corner> high)
            {
                low.Clear();
                high.Clear();

                for (int i = 0; i < polygon.Count; i++)
                {
                    Corner from = polygon[i], to = polygon[(i + 1) % polygon.Count];
                    float dFrom = Depth(from.depth) - limit, dTo = Depth(to.depth) - limit;

                    if (dFrom <= 0) low.Add(from);
                    if (dFrom >= 0) high.Add(from);

                    if ((dFrom < 0 && dTo > 0) || (dFrom > 0 && dTo < 0))
                    {
                        Corner cut = dFrom < 0? Crossing(from, to, limit) : Crossing(to, from, limit);
                        low.Add(cut);
                        high.Add(cut);
                    }
                }
            }
            // Bisects from the lower end, so both triangles on an edge get the same vertex
            Corner Crossing(Corner lower, Corner upper, float limit)
            {
                float t0 = 0, t1 = 1;
                for (int i = 0; i < 24; i++)
                {
                    float t = (t0 + t1) * 0.5f;
                    if (Depth(Vector3.Lerp(lower.depth, upper.depth, t)) < limit)
                        t0 = t;
                    else
                        t1 = t;
                }

                float tCut = (t0 + t1) * 0.5f;
                return Corner.Weighted(lower, upper, upper, 1 - tCut, tCut, 0);
            }
            void AddPolygon(List<Corner> polygon)
            {
                if (polygon.Count < 3)
                    return;

                if (polygon.Count == 4)
                {
                    Write(polygon[0], polygon[1], polygon[2], polygon[3]);
                    return;
                }

                for (int i = 1; i + 1 < polygon.Count; i++)
                    Write(polygon[0], polygon[i], polygon[i + 1], polygon[i + 1]);
            }
            void Write(Corner a, Corner b, Corner c, Corner d)
            {
                a.Add(this); b.Add(this); c.Add(this); d.Add(this);
                textures.Add(texture);
            }
        }

        // Clipping scratch for SubdivideLastQuad (main thread only)
        static readonly Vector2[] sideOne = new Vector2[8], sideTwo = new Vector2[8];

        static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        Corner Read(int i) => new Corner { position = vertices[i], uv0 = UVs[0][i], uv1 = UVs[1][i], uv2 = UVs[2][i], shading = shading[i], depth = depths[i], color = colors[i] };

        void RemoveLast(int count)
        {
            int s = vertices.Count - count;
            vertices.RemoveRange(s, count);
            foreach (List<Vector3> uv in UVs)
                uv.RemoveRange(s, count);
            shading.RemoveRange(s, count);
            depths.RemoveRange(s, count);
            colors.RemoveRange(s, count);
        }

        struct Corner
        {
            public Vector3 position, uv0, uv1, uv2, shading, depth;
            public Vector4 color;

            public static Corner Weighted(Corner a, Corner b, Corner c, float wa, float wb, float wc) => new Corner
            {
                position = a.position * wa + b.position * wb + c.position * wc,
                uv0 = a.uv0 * wa + b.uv0 * wb + c.uv0 * wc,
                uv1 = a.uv1 * wa + b.uv1 * wb + c.uv1 * wc,
                uv2 = a.uv2 * wa + b.uv2 * wb + c.uv2 * wc,
                shading = a.shading * wa + b.shading * wb + c.shading * wc,
                depth = a.depth * wa + b.depth * wb + c.depth * wc,
                color = a.color * wa + b.color * wb + c.color * wc,
            };

            public void Add(MeshData data)
            {
                data.vertices.Add(position);
                data.UVs[0].Add(uv0);
                data.UVs[1].Add(uv1);
                data.UVs[2].Add(uv2);
                data.shading.Add(shading);
                data.depths.Add(depth);
                data.colors.Add(color);
            }
        }
    }
}