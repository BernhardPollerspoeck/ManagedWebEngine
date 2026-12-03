namespace ManagedWebEngine.Gpu.WebGl;

/// <summary>The GL ES 2.0 and WebGL enum values the validation layer checks.</summary>
internal static class Gl
{
    public const int NoError = 0, InvalidEnum = 0x0500, InvalidValue = 0x0501, InvalidOperation = 0x0502, OutOfMemory = 0x0505,
        InvalidFramebufferOperation = 0x0506, ContextLostWebGl = 0x9242;

    public const int DepthBufferBit = 0x100, StencilBufferBit = 0x400, ColorBufferBit = 0x4000;

    public const int Points = 0, Lines = 1, LineLoop = 2, LineStrip = 3, Triangles = 4, TriangleStrip = 5, TriangleFan = 6;

    public const int Byte = 0x1400, UnsignedByte = 0x1401, Short = 0x1402, UnsignedShort = 0x1403, Int = 0x1404, UnsignedInt = 0x1405,
        Float = 0x1406, HalfFloatOes = 0x8D61, UnsignedShort4444 = 0x8033, UnsignedShort5551 = 0x8034, UnsignedShort565 = 0x8363;

    public const int DepthComponent = 0x1902, Alpha = 0x1906, Rgb = 0x1907, Rgba = 0x1908, Luminance = 0x1909, LuminanceAlpha = 0x190A;

    public const int ArrayBuffer = 0x8892, ElementArrayBuffer = 0x8893, ArrayBufferBinding = 0x8894, ElementArrayBufferBinding = 0x8895,
        StreamDraw = 0x88E0, StaticDraw = 0x88E4, DynamicDraw = 0x88E8, BufferSize = 0x8764, BufferUsage = 0x8765;

    public const int Texture2D = 0x0DE1, TextureCubeMap = 0x8513, TextureCubeMapPositiveX = 0x8515, TextureCubeMapNegativeZ = 0x851A,
        Texture0 = 0x84C0, TextureBinding2D = 0x8069, TextureBindingCubeMap = 0x8514, ActiveTextureName = 0x84E0;

    public const int TextureMagFilter = 0x2800, TextureMinFilter = 0x2801, TextureWrapS = 0x2802, TextureWrapT = 0x2803,
        TextureMaxAnisotropyExt = 0x84FE, MaxTextureMaxAnisotropyExt = 0x84FF;

    public const int Nearest = 0x2600, Linear = 0x2601, NearestMipmapNearest = 0x2700, LinearMipmapNearest = 0x2701,
        NearestMipmapLinear = 0x2702, LinearMipmapLinear = 0x2703, Repeat = 0x2901, ClampToEdge = 0x812F, MirroredRepeat = 0x8370;

    public const int Framebuffer = 0x8D40, Renderbuffer = 0x8D41, FramebufferBinding = 0x8CA6, RenderbufferBinding = 0x8CA7,
        ColorAttachment0 = 0x8CE0, DepthAttachment = 0x8D00, StencilAttachment = 0x8D20, DepthStencilAttachment = 0x821A;

    public const int FramebufferComplete = 0x8CD5, FramebufferIncompleteAttachment = 0x8CD6, FramebufferIncompleteMissingAttachment = 0x8CD7,
        FramebufferIncompleteDimensions = 0x8CD9, FramebufferUnsupported = 0x8CDD;

    public const int FramebufferAttachmentObjectType = 0x8CD0, FramebufferAttachmentObjectName = 0x8CD1,
        FramebufferAttachmentTextureLevel = 0x8CD2, FramebufferAttachmentTextureCubeMapFace = 0x8CD3;

    public const int Rgba4 = 0x8056, Rgb5A1 = 0x8057, Rgb565 = 0x8D62, DepthComponent16 = 0x81A5, StencilIndex8 = 0x8D48,
        DepthStencil = 0x84F9, Rgba8Oes = 0x8058, Depth24Stencil8Oes = 0x88F0;

    public const int RenderbufferWidth = 0x8D42, RenderbufferHeight = 0x8D43, RenderbufferInternalFormat = 0x8D44,
        RenderbufferRedSize = 0x8D50, RenderbufferStencilSize = 0x8D55;

    public const int FragmentShader = 0x8B30, VertexShader = 0x8B31, ShaderType = 0x8B4F, DeleteStatus = 0x8B80, CompileStatus = 0x8B81,
        LinkStatus = 0x8B82, ValidateStatus = 0x8B83, AttachedShaders = 0x8B85, ActiveUniforms = 0x8B86, ActiveAttributes = 0x8B89,
        CurrentProgram = 0x8B8D;

    public const int LowFloat = 0x8DF0, MediumFloat = 0x8DF1, HighFloat = 0x8DF2, LowInt = 0x8DF3, MediumInt = 0x8DF4, HighInt = 0x8DF5;

    public const int FloatVec2 = 0x8B50, FloatVec3 = 0x8B51, FloatVec4 = 0x8B52, IntVec2 = 0x8B53, IntVec3 = 0x8B54, IntVec4 = 0x8B55,
        Bool = 0x8B56, BoolVec2 = 0x8B57, BoolVec3 = 0x8B58, BoolVec4 = 0x8B59, FloatMat2 = 0x8B5A, FloatMat3 = 0x8B5B, FloatMat4 = 0x8B5C,
        Sampler2D = 0x8B5E, SamplerCube = 0x8B60;

    public const int VertexAttribArrayEnabled = 0x8622, VertexAttribArraySize = 0x8623, VertexAttribArrayStride = 0x8624,
        VertexAttribArrayType = 0x8625, CurrentVertexAttrib = 0x8626, VertexAttribArrayPointer = 0x8645,
        VertexAttribArrayNormalized = 0x886A, VertexAttribArrayBufferBinding = 0x889F, VertexAttribArrayDivisorAngle = 0x88FE;

    public const int MaxVertexAttribs = 0x8869, MaxTextureSize = 0x0D33, MaxCubeMapTextureSize = 0x851C, MaxRenderbufferSize = 0x84E8,
        MaxCombinedTextureImageUnits = 0x8B4D, MaxTextureImageUnits = 0x8872, MaxVertexTextureImageUnits = 0x8B4C,
        MaxVertexUniformVectors = 0x8DFB, MaxFragmentUniformVectors = 0x8DFD, MaxVaryingVectors = 0x8DFC, MaxViewportDims = 0x0D3A;

    public const int UnpackAlignment = 0x0CF5, PackAlignment = 0x0D05, UnpackFlipYWebGl = 0x9240, UnpackPremultiplyAlphaWebGl = 0x9241,
        UnpackColorspaceConversionWebGl = 0x9243, BrowserDefaultWebGl = 0x9244;

    public const int Vendor = 0x1F00, RendererName = 0x1F01, Version = 0x1F02, ShadingLanguageVersion = 0x8B8C,
        ImplementationColorReadType = 0x8B9A, ImplementationColorReadFormat = 0x8B9B, CompressedTextureFormats = 0x86A3,
        UnmaskedVendorWebGl = 0x9245, UnmaskedRendererWebGl = 0x9246;

    public const int ColorClearValue = 0x0C22, ColorWritemask = 0x0C23, DepthClearValue = 0x0B73, DepthWritemask = 0x0B72,
        StencilClearValue = 0x0B91, StencilWritemask = 0x0B98, StencilBackWritemask = 0x8CA5, ScissorTest = 0x0C11;

    public const int Front = 0x0404, Back = 0x0405, FrontAndBack = 0x0408, Cw = 0x0900, Ccw = 0x0901;

    public const int Blend = 0x0BE2, CullFaceCap = 0x0B44, DepthTest = 0x0B71, Dither = 0x0BD0, PolygonOffsetFill = 0x8037,
        SampleAlphaToCoverage = 0x809E, SampleCoverage = 0x80A0, StencilTest = 0x0B90;

    public const int FuncAdd = 0x8006, FuncSubtract = 0x800A, FuncReverseSubtract = 0x800B;

    public const int Never = 0x0200, Always = 0x0207, Keep = 0x1E00, Zero = 0, Invert = 0x150A, Replace = 0x1E01, Incr = 0x1E02,
        Decr = 0x1E03, IncrWrap = 0x8507, DecrWrap = 0x8508;

    public const int GenerateMipmapHint = 0x8192, FragmentShaderDerivativeHintOes = 0x8B8B, DontCare = 0x1100, Fastest = 0x1101, Nicest = 0x1102;

    public static string ErrorName(int error) => error switch
    {
        InvalidEnum => "INVALID_ENUM",
        InvalidValue => "INVALID_VALUE",
        InvalidOperation => "INVALID_OPERATION",
        OutOfMemory => "OUT_OF_MEMORY",
        InvalidFramebufferOperation => "INVALID_FRAMEBUFFER_OPERATION",
        ContextLostWebGl => "CONTEXT_LOST_WEBGL",
        _ => "0x" + error.ToString("X4", System.Globalization.CultureInfo.InvariantCulture),
    };
}
