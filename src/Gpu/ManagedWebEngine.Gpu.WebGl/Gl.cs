namespace ManagedWebEngine.Gpu.WebGl;

/// <summary>The GL ES 2.0 and 3.0 and WebGL enum values the validation layer checks.</summary>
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

    // WebGL 2.0 (OpenGL ES 3.0).
    public const int Red = 0x1903, Rg = 0x8227, RedInteger = 0x8D94, RgInteger = 0x8228, RgbInteger = 0x8D98, RgbaInteger = 0x8D99,
        HalfFloat = 0x140B, UnsignedInt2101010Rev = 0x8368, UnsignedInt10F11F11FRev = 0x8C3B, UnsignedInt5999Rev = 0x8C3E,
        UnsignedInt248 = 0x84FA, Float32UnsignedInt248Rev = 0x8DAD;

    public const int R8 = 0x8229, R8Snorm = 0x8F94, R16F = 0x822D, R32F = 0x822E, R8ui = 0x8232, R8i = 0x8231, R16ui = 0x8234,
        R16i = 0x8233, R32ui = 0x8236, R32i = 0x8235, Rg8 = 0x822B, Rg8Snorm = 0x8F95, Rg16F = 0x822F, Rg32F = 0x8230, Rg8ui = 0x8238,
        Rg8i = 0x8237, Rg16ui = 0x823A, Rg16i = 0x8239, Rg32ui = 0x823C, Rg32i = 0x823B, Rgb8 = 0x8051, Srgb8 = 0x8C41,
        Rgb8Snorm = 0x8F96, R11FG11FB10F = 0x8C3A, Rgb9E5 = 0x8C3D, Rgb16F = 0x881B, Rgb32F = 0x8815, Rgb8ui = 0x8D7D, Rgb8i = 0x8D8F,
        Rgb16ui = 0x8D77, Rgb16i = 0x8D89, Rgb32ui = 0x8D71, Rgb32i = 0x8D83, Rgba8 = 0x8058, Srgb8Alpha8 = 0x8C43,
        Rgba8Snorm = 0x8F97, Rgb10A2 = 0x8059, Rgba16F = 0x881A, Rgba32F = 0x8814, Rgba8ui = 0x8D7C, Rgba8i = 0x8D8E,
        Rgb10A2ui = 0x906F, Rgba16ui = 0x8D76, Rgba16i = 0x8D88, Rgba32ui = 0x8D70, Rgba32i = 0x8D82, DepthComponent24 = 0x81A6,
        DepthComponent32F = 0x8CAC, Depth24Stencil8 = 0x88F0, Depth32FStencil8 = 0x8CAD;

    public const int CopyReadBuffer = 0x8F36, CopyWriteBuffer = 0x8F37, PixelPackBuffer = 0x88EB, PixelUnpackBuffer = 0x88EC,
        TransformFeedbackBuffer = 0x8C8E, UniformBuffer = 0x8A11, StreamRead = 0x88E1, StreamCopy = 0x88E2, StaticRead = 0x88E5,
        StaticCopy = 0x88E6, DynamicRead = 0x88E9, DynamicCopy = 0x88EA, MapReadBit = 0x0001;

    public const int Texture3D = 0x806F, Texture2DArray = 0x8C1A, TextureBinding3D = 0x806A, TextureBinding2DArray = 0x8C1D,
        TextureWrapR = 0x8072, TextureMinLod = 0x813A, TextureMaxLod = 0x813B, TextureBaseLevel = 0x813C, TextureMaxLevel = 0x813D,
        TextureCompareMode = 0x884C, TextureCompareFunc = 0x884D, CompareRefToTexture = 0x884E, TextureImmutableFormat = 0x912F,
        TextureImmutableLevels = 0x82DF, Max3DTextureSize = 0x8073, MaxArrayTextureLayers = 0x88FF;

    public const int ReadFramebuffer = 0x8CA8, DrawFramebuffer = 0x8CA9, ReadFramebufferBinding = 0x8CAA, MaxColorAttachments = 0x8CDF,
        MaxDrawBuffers = 0x8824, DrawBuffer0 = 0x8825, ReadBufferName = 0x0C02, ColorName = 0x1800, DepthName = 0x1801,
        StencilName = 0x1802, BackName = 0x0405, NoneName = 0, FramebufferIncompleteMultisample = 0x8D56, FramebufferAttachmentTextureLayer = 0x8CD4,
        MaxSamples = 0x8D57, RenderbufferSamples = 0x8CAB, Samples = 0x80A9;

    public const int VertexArrayBinding = 0x85B5, VertexAttribArrayInteger = 0x88FD, VertexAttribArrayDivisor = 0x88FE,
        SamplerBinding = 0x8919, TransformFeedbackBinding = 0x8E25, TransformFeedbackActive = 0x8E24, TransformFeedbackPaused = 0x8E23,
        InterleavedAttribs = 0x8C8C, SeparateAttribs = 0x8C8D, TransformFeedbackBufferBinding = 0x8C8F, TransformFeedbackBufferStart = 0x8C84,
        TransformFeedbackBufferSize = 0x8C85, MaxTransformFeedbackSeparateAttribs = 0x8C8B, TransformFeedbackVaryings = 0x8C83,
        TransformFeedbackBufferMode = 0x8C7F, RasterizerDiscard = 0x8C89;

    public const int UniformBufferBinding = 0x8A28, UniformBufferStart = 0x8A29, UniformBufferSize = 0x8A2A, MaxUniformBufferBindings = 0x8A2F,
        UniformBufferOffsetAlignment = 0x8A34, ActiveUniformBlocks = 0x8A36, UniformBlockBinding = 0x8A3F, UniformBlockDataSize = 0x8A40,
        UniformBlockActiveUniforms = 0x8A42, UniformBlockActiveUniformIndices = 0x8A43, UniformBlockReferencedByVertexShader = 0x8A44,
        UniformBlockReferencedByFragmentShader = 0x8A46, InvalidIndex = -1;

    public const int AnySamplesPassed = 0x8C2F, AnySamplesPassedConservative = 0x8D6A, TransformFeedbackPrimitivesWritten = 0x8C88,
        CurrentQuery = 0x8865, QueryResult = 0x8866, QueryResultAvailable = 0x8867;

    public const int SyncGpuCommandsComplete = 0x9117, ObjectType = 0x9112, SyncCondition = 0x9113, SyncStatus = 0x9114, SyncFlags = 0x9115,
        SyncFence = 0x9116, Unsignaled = 0x9118, Signaled = 0x9119, AlreadySignaled = 0x911A, TimeoutExpired = 0x911B,
        ConditionSatisfied = 0x911C, WaitFailed = 0x911D, SyncFlushCommandsBit = 1;

    public const int Min = 0x8007, Max = 0x8008, UnsignedIntVec2 = 0x8DC6, UnsignedIntVec3 = 0x8DC7, UnsignedIntVec4 = 0x8DC8,
        FloatMat2x3 = 0x8B65, FloatMat2x4 = 0x8B66, FloatMat3x2 = 0x8B67, FloatMat3x4 = 0x8B68, FloatMat4x2 = 0x8B69, FloatMat4x3 = 0x8B6A,
        Sampler3D = 0x8B5F, Sampler2DShadow = 0x8B62, Sampler2DArray = 0x8DC1, Sampler2DArrayShadow = 0x8DC4, SamplerCubeShadow = 0x8DC5,
        IntSampler2D = 0x8DCA, IntSampler3D = 0x8DCB, IntSamplerCube = 0x8DCC, IntSampler2DArray = 0x8DCF, UnsignedIntSampler2D = 0x8DD2,
        UnsignedIntSampler3D = 0x8DD3, UnsignedIntSamplerCube = 0x8DD4, UnsignedIntSampler2DArray = 0x8DD7;

    public const int PackRowLength = 0x0D02, PackSkipRows = 0x0D03, PackSkipPixels = 0x0D04, UnpackRowLength = 0x0CF2,
        UnpackImageHeight = 0x806E, UnpackSkipImages = 0x806D, UnpackSkipRows = 0x0CF3, UnpackSkipPixels = 0x0CF4,
        PixelPackBufferBinding = 0x88ED, PixelUnpackBufferBinding = 0x88EF, CopyReadBufferBinding = 0x8F36, CopyWriteBufferBinding = 0x8F37,
        MaxElementIndex = 0x8D6B, MaxServerWaitTimeout = 0x9111, MaxVertexUniformComponents = 0x8B4A, MaxFragmentUniformComponents = 0x8B49,
        MaxVaryingComponents = 0x8B4B, MaxElementsIndices = 0x80E9, MaxElementsVertices = 0x80E8, MaxTextureLodBias = 0x84FD,
        MaxVertexUniformBlocks = 0x8A2B, MaxFragmentUniformBlocks = 0x8A2D, MaxCombinedUniformBlocks = 0x8A2E, MaxUniformBlockSize = 0x8A30,
        MaxVertexOutputComponents = 0x9122, MaxFragmentInputComponents = 0x9125, MaxProgramTexelOffset = 0x8905, MinProgramTexelOffset = 0x8904,
        MaxTransformFeedbackInterleavedComponents = 0x8C8A, MaxTransformFeedbackSeparateComponents = 0x8C80,
        MaxCombinedVertexUniformComponents = 0x8A31, MaxCombinedFragmentUniformComponents = 0x8A33, MajorVersion = 0x821B, MinorVersion = 0x821C,
        FragmentShaderDerivativeHint = 0x8B8B, PrimitiveRestartFixedIndex = 0x8D69, MaxClientWaitTimeoutWebGl = 0x9247;

    public const int NumSampleCounts = 0x9380;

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
