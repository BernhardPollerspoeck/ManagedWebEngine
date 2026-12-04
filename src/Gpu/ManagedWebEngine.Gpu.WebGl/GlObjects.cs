namespace ManagedWebEngine.Gpu.WebGl;

/// <summary>A WebGL object of one context and one generation of it (a restored context starts a new one).</summary>
internal abstract class GlObject(WebGlContext owner, int generation, uint name) : IWebGlObject
{
    public abstract WebGlObjectKind Kind { get; }

    public WebGlContext Owner { get; } = owner;

    public int Generation { get; } = generation;

    /// <summary>The driver's name.</summary>
    public uint Name { get; } = name;

    /// <summary>The script called delete on it.</summary>
    public bool Deleted { get; set; }
}

internal sealed class GlBuffer(WebGlContext owner, int generation, uint name) : GlObject(owner, generation, name)
{
    public override WebGlObjectKind Kind => WebGlObjectKind.Buffer;

    /// <summary>ARRAY_BUFFER or ELEMENT_ARRAY_BUFFER once bound; WebGL 1 never lets a buffer change its kind.</summary>
    public int Target { get; set; }

    public long Size { get; set; }

    public int Usage { get; set; } = Gl.StaticDraw;

    /// <summary>A copy of an element array buffer's data, for the index range checks of drawElements.</summary>
    public byte[]? Shadow { get; set; }
}

internal sealed class GlTexture(WebGlContext owner, int generation, uint name) : GlObject(owner, generation, name)
{
    public override WebGlObjectKind Kind => WebGlObjectKind.Texture;

    public int Target { get; set; }

    /// <summary>The defined images: (face target, level) to size, format and type.</summary>
    public Dictionary<(int Target, int Level), (int Width, int Height, int Format, int Type)> Levels { get; } = [];
}

internal sealed class GlRenderbuffer(WebGlContext owner, int generation, uint name) : GlObject(owner, generation, name)
{
    public override WebGlObjectKind Kind => WebGlObjectKind.Renderbuffer;

    public bool EverBound { get; set; }

    public int Width { get; set; }

    public int Height { get; set; }

    public int InternalFormat { get; set; } = Gl.Rgba4;

    /// <summary>False from renderbufferStorage until the first use clears it.</summary>
    public bool Initialized { get; set; } = true;
}

/// <summary>What is attached at one attachment point of a framebuffer.</summary>
internal readonly record struct GlAttachment(GlObject Object, int TexTarget, int Level);

internal sealed class GlFramebuffer(WebGlContext owner, int generation, uint name) : GlObject(owner, generation, name)
{
    public override WebGlObjectKind Kind => WebGlObjectKind.Framebuffer;

    public bool EverBound { get; set; }

    public Dictionary<int, GlAttachment> Attachments { get; } = [];
}

internal sealed class GlShader(WebGlContext owner, int generation, uint name, int type) : GlObject(owner, generation, name)
{
    public override WebGlObjectKind Kind => WebGlObjectKind.Shader;

    public int Type { get; } = type;

    public string Source { get; set; } = "";

    public bool Compiled { get; set; }

    public string Log { get; set; } = "";
}

/// <summary>An active uniform of a linked program: one per array element.</summary>
internal readonly record struct GlUniform(int Location, int Type, int ArraySize, bool IsArray);

internal sealed class GlProgram(WebGlContext owner, int generation, uint name) : GlObject(owner, generation, name)
{
    public override WebGlObjectKind Kind => WebGlObjectKind.Program;

    public List<GlShader> Shaders { get; } = [];

    public bool Linked { get; set; }

    /// <summary>Counts the successful links: a uniform location of an older link is no longer valid.</summary>
    public int LinkCount { get; set; }

    public string Log { get; set; } = "";

    /// <summary>The active attributes' locations after the last link.</summary>
    public List<int> AttribLocations { get; } = [];

    /// <summary>The active uniforms after the last link, by name ("a", "a[0]", "a[1]", …).</summary>
    public Dictionary<string, GlUniform> Uniforms { get; } = [];
}

internal sealed class GlUniformLocation(WebGlContext owner, int generation, GlProgram program, int linkCount, GlUniform uniform)
    : GlObject(owner, generation, 0)
{
    public override WebGlObjectKind Kind => WebGlObjectKind.UniformLocation;

    public GlProgram Program { get; } = program;

    public int LinkCount { get; } = linkCount;

    public GlUniform Uniform { get; } = uniform;
}
