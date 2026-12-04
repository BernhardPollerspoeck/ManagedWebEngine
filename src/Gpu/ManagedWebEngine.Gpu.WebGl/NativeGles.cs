using System.Runtime.InteropServices;
using System.Text;

namespace ManagedWebEngine.Gpu.WebGl;

/// <summary>
/// The driver's OpenGL ES 2.0 entry points as function pointers, resolved once per context by the EGL loader (exports of
/// libGLESv2 first, eglGetProcAddress for the rest). Own P/Invoke, no binding package.
/// </summary>
internal sealed unsafe partial class NativeGles : Gles
{
    private const int GlExtensions = 0x1F03;
    private const int GlInfoLogLength = 0x8B84;
    private const int GlActiveAttributeMaxLength = 0x8B8A;
    private const int GlActiveUniformMaxLength = 0x8B87;

    private readonly delegate* unmanaged<int, byte*> _GetString;
    private readonly delegate* unmanaged<uint, int, byte**, int*, void> _ShaderSource;
    private readonly delegate* unmanaged<uint, int, int*, byte*, void> _GetShaderInfoLog;
    private readonly delegate* unmanaged<uint, int, int*, byte*, void> _GetProgramInfoLog;
    private readonly delegate* unmanaged<uint, uint, int, int*, int*, int*, byte*, void> _GetActiveAttrib;
    private readonly delegate* unmanaged<uint, uint, int, int*, int*, int*, byte*, void> _GetActiveUniform;
    private readonly delegate* unmanaged<int, void> _ActiveTexture;
    private readonly delegate* unmanaged<uint, uint, void> _AttachShader;
    private readonly delegate* unmanaged<uint, uint, byte*, void> _BindAttribLocation;
    private readonly delegate* unmanaged<int, uint, void> _BindBuffer;
    private readonly delegate* unmanaged<int, uint, void> _BindFramebuffer;
    private readonly delegate* unmanaged<int, uint, void> _BindRenderbuffer;
    private readonly delegate* unmanaged<int, uint, void> _BindTexture;
    private readonly delegate* unmanaged<float, float, float, float, void> _BlendColor;
    private readonly delegate* unmanaged<int, void> _BlendEquation;
    private readonly delegate* unmanaged<int, int, void> _BlendEquationSeparate;
    private readonly delegate* unmanaged<int, int, void> _BlendFunc;
    private readonly delegate* unmanaged<int, int, int, int, void> _BlendFuncSeparate;
    private readonly delegate* unmanaged<int, nint, void*, int, void> _BufferData;
    private readonly delegate* unmanaged<int, nint, void*, void> _BufferSubData;
    private readonly delegate* unmanaged<int, int> _CheckFramebufferStatus;
    private readonly delegate* unmanaged<int, void> _Clear;
    private readonly delegate* unmanaged<float, float, float, float, void> _ClearColor;
    private readonly delegate* unmanaged<float, void> _ClearDepthf;
    private readonly delegate* unmanaged<int, void> _ClearStencil;
    private readonly delegate* unmanaged<byte, byte, byte, byte, void> _ColorMask;
    private readonly delegate* unmanaged<uint, void> _CompileShader;
    private readonly delegate* unmanaged<int, int, int, int, int, int, void*, void> _CompressedTexImage2D;
    private readonly delegate* unmanaged<int, int, int, int, int, int, int, void*, void> _CompressedTexSubImage2D;
    private readonly delegate* unmanaged<int, int, int, int, int, int, int, int, void> _CopyTexImage2D;
    private readonly delegate* unmanaged<int, int, int, int, int, int, int, int, void> _CopyTexSubImage2D;
    private readonly delegate* unmanaged<uint> _CreateProgram;
    private readonly delegate* unmanaged<int, uint> _CreateShader;
    private readonly delegate* unmanaged<int, void> _CullFace;
    private readonly delegate* unmanaged<int, uint*, void> _DeleteBuffer;
    private readonly delegate* unmanaged<int, uint*, void> _DeleteFramebuffer;
    private readonly delegate* unmanaged<uint, void> _DeleteProgram;
    private readonly delegate* unmanaged<int, uint*, void> _DeleteRenderbuffer;
    private readonly delegate* unmanaged<uint, void> _DeleteShader;
    private readonly delegate* unmanaged<int, uint*, void> _DeleteTexture;
    private readonly delegate* unmanaged<int, void> _DepthFunc;
    private readonly delegate* unmanaged<byte, void> _DepthMask;
    private readonly delegate* unmanaged<float, float, void> _DepthRangef;
    private readonly delegate* unmanaged<uint, uint, void> _DetachShader;
    private readonly delegate* unmanaged<int, void> _Disable;
    private readonly delegate* unmanaged<uint, void> _DisableVertexAttribArray;
    private readonly delegate* unmanaged<int, int, int, void> _DrawArrays;
    private readonly delegate* unmanaged<int, int, int, nint, void> _DrawElements;
    private readonly delegate* unmanaged<int, void> _Enable;
    private readonly delegate* unmanaged<uint, void> _EnableVertexAttribArray;
    private readonly delegate* unmanaged<void> _Finish;
    private readonly delegate* unmanaged<void> _Flush;
    private readonly delegate* unmanaged<int, int, int, uint, void> _FramebufferRenderbuffer;
    private readonly delegate* unmanaged<int, int, int, uint, int, void> _FramebufferTexture2D;
    private readonly delegate* unmanaged<int, void> _FrontFace;
    private readonly delegate* unmanaged<int, uint*, void> _GenBuffer;
    private readonly delegate* unmanaged<int, uint*, void> _GenFramebuffer;
    private readonly delegate* unmanaged<int, uint*, void> _GenRenderbuffer;
    private readonly delegate* unmanaged<int, uint*, void> _GenTexture;
    private readonly delegate* unmanaged<int, void> _GenerateMipmap;
    private readonly delegate* unmanaged<uint, byte*, int> _GetAttribLocation;
    private readonly delegate* unmanaged<int, void*, void> _GetBooleanv;
    private readonly delegate* unmanaged<int> _GetError;
    private readonly delegate* unmanaged<int, float*, void> _GetFloatv;
    private readonly delegate* unmanaged<int, int, int, int*, void> _GetFramebufferAttachmentParameteriv;
    private readonly delegate* unmanaged<int, int*, void> _GetIntegerv;
    private readonly delegate* unmanaged<uint, int, int*, void> _GetProgramiv;
    private readonly delegate* unmanaged<int, int, int*, void> _GetRenderbufferParameteriv;
    private readonly delegate* unmanaged<uint, int, int*, void> _GetShaderiv;
    private readonly delegate* unmanaged<int, int, int*, int*, void> _GetShaderPrecisionFormat;
    private readonly delegate* unmanaged<int, int, int*, void> _GetTexParameteriv;
    private readonly delegate* unmanaged<int, int, float*, void> _GetTexParameterfv;
    private readonly delegate* unmanaged<uint, int, float*, void> _GetUniformfv;
    private readonly delegate* unmanaged<uint, int, int*, void> _GetUniformiv;
    private readonly delegate* unmanaged<uint, byte*, int> _GetUniformLocation;
    private readonly delegate* unmanaged<int, int, void> _Hint;
    private readonly delegate* unmanaged<int, byte> _IsEnabled;
    private readonly delegate* unmanaged<float, void> _LineWidth;
    private readonly delegate* unmanaged<uint, void> _LinkProgram;
    private readonly delegate* unmanaged<int, int, void> _PixelStorei;
    private readonly delegate* unmanaged<float, float, void> _PolygonOffset;
    private readonly delegate* unmanaged<int, int, int, int, int, int, void*, void> _ReadPixels;
    private readonly delegate* unmanaged<int, int, int, int, void> _RenderbufferStorage;
    private readonly delegate* unmanaged<float, byte, void> _SampleCoverage;
    private readonly delegate* unmanaged<int, int, int, int, void> _Scissor;
    private readonly delegate* unmanaged<int, int, uint, void> _StencilFunc;
    private readonly delegate* unmanaged<int, int, int, uint, void> _StencilFuncSeparate;
    private readonly delegate* unmanaged<uint, void> _StencilMask;
    private readonly delegate* unmanaged<int, uint, void> _StencilMaskSeparate;
    private readonly delegate* unmanaged<int, int, int, void> _StencilOp;
    private readonly delegate* unmanaged<int, int, int, int, void> _StencilOpSeparate;
    private readonly delegate* unmanaged<int, int, int, int, int, int, int, int, void*, void> _TexImage2D;
    private readonly delegate* unmanaged<int, int, float, void> _TexParameterf;
    private readonly delegate* unmanaged<int, int, int, void> _TexParameteri;
    private readonly delegate* unmanaged<int, int, int, int, int, int, int, int, void*, void> _TexSubImage2D;
    private readonly delegate* unmanaged<int, int, float*, void> _Uniform1fv;
    private readonly delegate* unmanaged<int, int, float*, void> _Uniform2fv;
    private readonly delegate* unmanaged<int, int, float*, void> _Uniform3fv;
    private readonly delegate* unmanaged<int, int, float*, void> _Uniform4fv;
    private readonly delegate* unmanaged<int, int, int*, void> _Uniform1iv;
    private readonly delegate* unmanaged<int, int, int*, void> _Uniform2iv;
    private readonly delegate* unmanaged<int, int, int*, void> _Uniform3iv;
    private readonly delegate* unmanaged<int, int, int*, void> _Uniform4iv;
    private readonly delegate* unmanaged<int, int, byte, float*, void> _UniformMatrix2fv;
    private readonly delegate* unmanaged<int, int, byte, float*, void> _UniformMatrix3fv;
    private readonly delegate* unmanaged<int, int, byte, float*, void> _UniformMatrix4fv;
    private readonly delegate* unmanaged<uint, void> _UseProgram;
    private readonly delegate* unmanaged<uint, void> _ValidateProgram;
    private readonly delegate* unmanaged<uint, float*, void> _VertexAttrib1fv;
    private readonly delegate* unmanaged<uint, float*, void> _VertexAttrib2fv;
    private readonly delegate* unmanaged<uint, float*, void> _VertexAttrib3fv;
    private readonly delegate* unmanaged<uint, float*, void> _VertexAttrib4fv;
    private readonly delegate* unmanaged<uint, int, int, byte, int, nint, void> _VertexAttribPointer;
    private readonly delegate* unmanaged<int, int, int, int, void> _Viewport;
    private readonly delegate* unmanaged<int, int, int, int, void> _DrawArraysInstanced;
    private readonly delegate* unmanaged<int, int, int, nint, int, void> _DrawElementsInstanced;
    private readonly delegate* unmanaged<uint, uint, void> _VertexAttribDivisor;


    /// <param name="load">Resolves a GL entry point by name; zero if the driver has none.</param>
    public NativeGles(Func<string, nint> load)
    {
        nint Required(string name)
        {
            var address = load(name);
            return address != 0 ? address : throw new EntryPointNotFoundException(name);
        }

        _GetString = (delegate* unmanaged<int, byte*>)Required("glGetString");
        _ShaderSource = (delegate* unmanaged<uint, int, byte**, int*, void>)Required("glShaderSource");
        _GetShaderInfoLog = (delegate* unmanaged<uint, int, int*, byte*, void>)Required("glGetShaderInfoLog");
        _GetProgramInfoLog = (delegate* unmanaged<uint, int, int*, byte*, void>)Required("glGetProgramInfoLog");
        _GetActiveAttrib = (delegate* unmanaged<uint, uint, int, int*, int*, int*, byte*, void>)Required("glGetActiveAttrib");
        _GetActiveUniform = (delegate* unmanaged<uint, uint, int, int*, int*, int*, byte*, void>)Required("glGetActiveUniform");

        _ActiveTexture = (delegate* unmanaged<int, void>)Required("glActiveTexture");
        _AttachShader = (delegate* unmanaged<uint, uint, void>)Required("glAttachShader");
        _BindAttribLocation = (delegate* unmanaged<uint, uint, byte*, void>)Required("glBindAttribLocation");
        _BindBuffer = (delegate* unmanaged<int, uint, void>)Required("glBindBuffer");
        _BindFramebuffer = (delegate* unmanaged<int, uint, void>)Required("glBindFramebuffer");
        _BindRenderbuffer = (delegate* unmanaged<int, uint, void>)Required("glBindRenderbuffer");
        _BindTexture = (delegate* unmanaged<int, uint, void>)Required("glBindTexture");
        _BlendColor = (delegate* unmanaged<float, float, float, float, void>)Required("glBlendColor");
        _BlendEquation = (delegate* unmanaged<int, void>)Required("glBlendEquation");
        _BlendEquationSeparate = (delegate* unmanaged<int, int, void>)Required("glBlendEquationSeparate");
        _BlendFunc = (delegate* unmanaged<int, int, void>)Required("glBlendFunc");
        _BlendFuncSeparate = (delegate* unmanaged<int, int, int, int, void>)Required("glBlendFuncSeparate");
        _BufferData = (delegate* unmanaged<int, nint, void*, int, void>)Required("glBufferData");
        _BufferSubData = (delegate* unmanaged<int, nint, void*, void>)Required("glBufferSubData");
        _CheckFramebufferStatus = (delegate* unmanaged<int, int>)Required("glCheckFramebufferStatus");
        _Clear = (delegate* unmanaged<int, void>)Required("glClear");
        _ClearColor = (delegate* unmanaged<float, float, float, float, void>)Required("glClearColor");
        _ClearDepthf = (delegate* unmanaged<float, void>)Required("glClearDepthf");
        _ClearStencil = (delegate* unmanaged<int, void>)Required("glClearStencil");
        _ColorMask = (delegate* unmanaged<byte, byte, byte, byte, void>)Required("glColorMask");
        _CompileShader = (delegate* unmanaged<uint, void>)Required("glCompileShader");
        _CompressedTexImage2D = (delegate* unmanaged<int, int, int, int, int, int, void*, void>)Required("glCompressedTexImage2D");
        _CompressedTexSubImage2D = (delegate* unmanaged<int, int, int, int, int, int, int, void*, void>)Required("glCompressedTexSubImage2D");
        _CopyTexImage2D = (delegate* unmanaged<int, int, int, int, int, int, int, int, void>)Required("glCopyTexImage2D");
        _CopyTexSubImage2D = (delegate* unmanaged<int, int, int, int, int, int, int, int, void>)Required("glCopyTexSubImage2D");
        _CreateProgram = (delegate* unmanaged<uint>)Required("glCreateProgram");
        _CreateShader = (delegate* unmanaged<int, uint>)Required("glCreateShader");
        _CullFace = (delegate* unmanaged<int, void>)Required("glCullFace");
        _DeleteBuffer = (delegate* unmanaged<int, uint*, void>)Required("glDeleteBuffers");
        _DeleteFramebuffer = (delegate* unmanaged<int, uint*, void>)Required("glDeleteFramebuffers");
        _DeleteProgram = (delegate* unmanaged<uint, void>)Required("glDeleteProgram");
        _DeleteRenderbuffer = (delegate* unmanaged<int, uint*, void>)Required("glDeleteRenderbuffers");
        _DeleteShader = (delegate* unmanaged<uint, void>)Required("glDeleteShader");
        _DeleteTexture = (delegate* unmanaged<int, uint*, void>)Required("glDeleteTextures");
        _DepthFunc = (delegate* unmanaged<int, void>)Required("glDepthFunc");
        _DepthMask = (delegate* unmanaged<byte, void>)Required("glDepthMask");
        _DepthRangef = (delegate* unmanaged<float, float, void>)Required("glDepthRangef");
        _DetachShader = (delegate* unmanaged<uint, uint, void>)Required("glDetachShader");
        _Disable = (delegate* unmanaged<int, void>)Required("glDisable");
        _DisableVertexAttribArray = (delegate* unmanaged<uint, void>)Required("glDisableVertexAttribArray");
        _DrawArrays = (delegate* unmanaged<int, int, int, void>)Required("glDrawArrays");
        _DrawElements = (delegate* unmanaged<int, int, int, nint, void>)Required("glDrawElements");
        _Enable = (delegate* unmanaged<int, void>)Required("glEnable");
        _EnableVertexAttribArray = (delegate* unmanaged<uint, void>)Required("glEnableVertexAttribArray");
        _Finish = (delegate* unmanaged<void>)Required("glFinish");
        _Flush = (delegate* unmanaged<void>)Required("glFlush");
        _FramebufferRenderbuffer = (delegate* unmanaged<int, int, int, uint, void>)Required("glFramebufferRenderbuffer");
        _FramebufferTexture2D = (delegate* unmanaged<int, int, int, uint, int, void>)Required("glFramebufferTexture2D");
        _FrontFace = (delegate* unmanaged<int, void>)Required("glFrontFace");
        _GenBuffer = (delegate* unmanaged<int, uint*, void>)Required("glGenBuffers");
        _GenFramebuffer = (delegate* unmanaged<int, uint*, void>)Required("glGenFramebuffers");
        _GenRenderbuffer = (delegate* unmanaged<int, uint*, void>)Required("glGenRenderbuffers");
        _GenTexture = (delegate* unmanaged<int, uint*, void>)Required("glGenTextures");
        _GenerateMipmap = (delegate* unmanaged<int, void>)Required("glGenerateMipmap");
        _GetAttribLocation = (delegate* unmanaged<uint, byte*, int>)Required("glGetAttribLocation");
        _GetBooleanv = (delegate* unmanaged<int, void*, void>)Required("glGetBooleanv");
        _GetError = (delegate* unmanaged<int>)Required("glGetError");
        _GetFloatv = (delegate* unmanaged<int, float*, void>)Required("glGetFloatv");
        _GetFramebufferAttachmentParameteriv = (delegate* unmanaged<int, int, int, int*, void>)Required("glGetFramebufferAttachmentParameteriv");
        _GetIntegerv = (delegate* unmanaged<int, int*, void>)Required("glGetIntegerv");
        _GetProgramiv = (delegate* unmanaged<uint, int, int*, void>)Required("glGetProgramiv");
        _GetRenderbufferParameteriv = (delegate* unmanaged<int, int, int*, void>)Required("glGetRenderbufferParameteriv");
        _GetShaderiv = (delegate* unmanaged<uint, int, int*, void>)Required("glGetShaderiv");
        _GetShaderPrecisionFormat = (delegate* unmanaged<int, int, int*, int*, void>)Required("glGetShaderPrecisionFormat");
        _GetTexParameteriv = (delegate* unmanaged<int, int, int*, void>)Required("glGetTexParameteriv");
        _GetTexParameterfv = (delegate* unmanaged<int, int, float*, void>)Required("glGetTexParameterfv");
        _GetUniformfv = (delegate* unmanaged<uint, int, float*, void>)Required("glGetUniformfv");
        _GetUniformiv = (delegate* unmanaged<uint, int, int*, void>)Required("glGetUniformiv");
        _GetUniformLocation = (delegate* unmanaged<uint, byte*, int>)Required("glGetUniformLocation");
        _Hint = (delegate* unmanaged<int, int, void>)Required("glHint");
        _IsEnabled = (delegate* unmanaged<int, byte>)Required("glIsEnabled");
        _LineWidth = (delegate* unmanaged<float, void>)Required("glLineWidth");
        _LinkProgram = (delegate* unmanaged<uint, void>)Required("glLinkProgram");
        _PixelStorei = (delegate* unmanaged<int, int, void>)Required("glPixelStorei");
        _PolygonOffset = (delegate* unmanaged<float, float, void>)Required("glPolygonOffset");
        _ReadPixels = (delegate* unmanaged<int, int, int, int, int, int, void*, void>)Required("glReadPixels");
        _RenderbufferStorage = (delegate* unmanaged<int, int, int, int, void>)Required("glRenderbufferStorage");
        _SampleCoverage = (delegate* unmanaged<float, byte, void>)Required("glSampleCoverage");
        _Scissor = (delegate* unmanaged<int, int, int, int, void>)Required("glScissor");
        _StencilFunc = (delegate* unmanaged<int, int, uint, void>)Required("glStencilFunc");
        _StencilFuncSeparate = (delegate* unmanaged<int, int, int, uint, void>)Required("glStencilFuncSeparate");
        _StencilMask = (delegate* unmanaged<uint, void>)Required("glStencilMask");
        _StencilMaskSeparate = (delegate* unmanaged<int, uint, void>)Required("glStencilMaskSeparate");
        _StencilOp = (delegate* unmanaged<int, int, int, void>)Required("glStencilOp");
        _StencilOpSeparate = (delegate* unmanaged<int, int, int, int, void>)Required("glStencilOpSeparate");
        _TexImage2D = (delegate* unmanaged<int, int, int, int, int, int, int, int, void*, void>)Required("glTexImage2D");
        _TexParameterf = (delegate* unmanaged<int, int, float, void>)Required("glTexParameterf");
        _TexParameteri = (delegate* unmanaged<int, int, int, void>)Required("glTexParameteri");
        _TexSubImage2D = (delegate* unmanaged<int, int, int, int, int, int, int, int, void*, void>)Required("glTexSubImage2D");
        _Uniform1fv = (delegate* unmanaged<int, int, float*, void>)Required("glUniform1fv");
        _Uniform2fv = (delegate* unmanaged<int, int, float*, void>)Required("glUniform2fv");
        _Uniform3fv = (delegate* unmanaged<int, int, float*, void>)Required("glUniform3fv");
        _Uniform4fv = (delegate* unmanaged<int, int, float*, void>)Required("glUniform4fv");
        _Uniform1iv = (delegate* unmanaged<int, int, int*, void>)Required("glUniform1iv");
        _Uniform2iv = (delegate* unmanaged<int, int, int*, void>)Required("glUniform2iv");
        _Uniform3iv = (delegate* unmanaged<int, int, int*, void>)Required("glUniform3iv");
        _Uniform4iv = (delegate* unmanaged<int, int, int*, void>)Required("glUniform4iv");
        _UniformMatrix2fv = (delegate* unmanaged<int, int, byte, float*, void>)Required("glUniformMatrix2fv");
        _UniformMatrix3fv = (delegate* unmanaged<int, int, byte, float*, void>)Required("glUniformMatrix3fv");
        _UniformMatrix4fv = (delegate* unmanaged<int, int, byte, float*, void>)Required("glUniformMatrix4fv");
        _UseProgram = (delegate* unmanaged<uint, void>)Required("glUseProgram");
        _ValidateProgram = (delegate* unmanaged<uint, void>)Required("glValidateProgram");
        _VertexAttrib1fv = (delegate* unmanaged<uint, float*, void>)Required("glVertexAttrib1fv");
        _VertexAttrib2fv = (delegate* unmanaged<uint, float*, void>)Required("glVertexAttrib2fv");
        _VertexAttrib3fv = (delegate* unmanaged<uint, float*, void>)Required("glVertexAttrib3fv");
        _VertexAttrib4fv = (delegate* unmanaged<uint, float*, void>)Required("glVertexAttrib4fv");
        _VertexAttribPointer = (delegate* unmanaged<uint, int, int, byte, int, nint, void>)Required("glVertexAttribPointer");
        _Viewport = (delegate* unmanaged<int, int, int, int, void>)Required("glViewport");
        _DrawArraysInstanced = (delegate* unmanaged<int, int, int, int, void>)Optional(load, "glDrawArraysInstanced");
        _DrawElementsInstanced = (delegate* unmanaged<int, int, int, nint, int, void>)Optional(load, "glDrawElementsInstanced");
        _VertexAttribDivisor = (delegate* unmanaged<uint, uint, void>)Optional(load, "glVertexAttribDivisor");
        Extensions = Marshal.PtrToStringUTF8((nint)_GetString(GlExtensions)) ?? "";
        LoadGles3(load);
    }

    public override string Extensions { get; }

    public override bool HasInstancing => _DrawArraysInstanced != null && _DrawElementsInstanced != null && _VertexAttribDivisor != null;

    public override void ShaderSource(uint shader, string source)
    {
        var bytes = Encoding.UTF8.GetBytes(source);
        var length = bytes.Length;
        fixed (byte* text = bytes)
        {
            var texts = text;
            _ShaderSource(shader, 1, &texts, &length);
        }
    }

    public override string GetShaderInfoLog(uint shader)
    {
        int length;
        _GetShaderiv(shader, GlInfoLogLength, &length);
        return ReadString(length, (size, written, buffer) => _GetShaderInfoLog(shader, size, written, buffer));
    }

    public override string GetProgramInfoLog(uint program)
    {
        int length;
        _GetProgramiv(program, GlInfoLogLength, &length);
        return ReadString(length, (size, written, buffer) => _GetProgramInfoLog(program, size, written, buffer));
    }

    public override (int Size, int Type, string Name)? GetActiveAttrib(uint program, uint index) =>
        ActiveInfo(program, index, GlActiveAttributeMaxLength, _GetActiveAttrib);

    public override (int Size, int Type, string Name)? GetActiveUniform(uint program, uint index) =>
        ActiveInfo(program, index, GlActiveUniformMaxLength, _GetActiveUniform);

    private (int Size, int Type, string Name)? ActiveInfo(uint program, uint index, int maxLengthName,
        delegate* unmanaged<uint, uint, int, int*, int*, int*, byte*, void> get)
    {
        int maxLength;
        _GetProgramiv(program, maxLengthName, &maxLength);
        var buffer = new byte[Math.Max(maxLength, 1) + 1];
        int written = 0, size = 0, type = 0;
        fixed (byte* name = buffer)
        {
            get(program, index, buffer.Length, &written, &size, &type, name);
        }

        return type == 0 ? null : (size, type, Encoding.UTF8.GetString(buffer, 0, Math.Clamp(written, 0, buffer.Length)));
    }

    private delegate void InfoLog(int size, int* written, byte* buffer);

    private static string ReadString(int length, InfoLog read)
    {
        if (length <= 0)
        {
            return "";
        }

        var buffer = new byte[length + 1];
        int written = 0;
        fixed (byte* text = buffer)
        {
            read(buffer.Length, &written, text);
        }

        return Encoding.UTF8.GetString(buffer, 0, Math.Clamp(written, 0, buffer.Length));
    }

    // The instanced draws: GLES 3's core names, then the extensions' suffixed ones.
    private static nint Optional(Func<string, nint> load, string name)
    {
        foreach (var candidate in new[] { name, name + "ANGLE", name + "EXT" })
        {
            if (load(candidate) is var address and not 0)
            {
                return address;
            }
        }

        return 0;
    }


    public override void ActiveTexture(int texture)
    {
        _ActiveTexture(texture);
    }

    public override void AttachShader(uint program, uint shader)
    {
        _AttachShader(program, shader);
    }

    public override void BindAttribLocation(uint program, uint index, string name)
    {
        fixed (byte* pname = Encoding.UTF8.GetBytes(name + "\0"))
        {
            _BindAttribLocation(program, index, pname);
        }
    }

    public override void BindBuffer(int target, uint buffer)
    {
        _BindBuffer(target, buffer);
    }

    public override void BindFramebuffer(int target, uint framebuffer)
    {
        _BindFramebuffer(target, framebuffer);
    }

    public override void BindRenderbuffer(int target, uint renderbuffer)
    {
        _BindRenderbuffer(target, renderbuffer);
    }

    public override void BindTexture(int target, uint texture)
    {
        _BindTexture(target, texture);
    }

    public override void BlendColor(float red, float green, float blue, float alpha)
    {
        _BlendColor(red, green, blue, alpha);
    }

    public override void BlendEquation(int mode)
    {
        _BlendEquation(mode);
    }

    public override void BlendEquationSeparate(int modeRgb, int modeAlpha)
    {
        _BlendEquationSeparate(modeRgb, modeAlpha);
    }

    public override void BlendFunc(int sfactor, int dfactor)
    {
        _BlendFunc(sfactor, dfactor);
    }

    public override void BlendFuncSeparate(int srcRgb, int dstRgb, int srcAlpha, int dstAlpha)
    {
        _BlendFuncSeparate(srcRgb, dstRgb, srcAlpha, dstAlpha);
    }

    public override void BufferData(int target, nint size, ReadOnlySpan<byte> data, int usage)
    {
        fixed (byte* pdata = data)
        {
            _BufferData(target, size, pdata, usage);
        }
    }

    public override void BufferSubData(int target, nint offset, ReadOnlySpan<byte> data)
    {
        fixed (byte* pdata = data)
        {
            _BufferSubData(target, offset, pdata);
        }
    }

    public override int CheckFramebufferStatus(int target)
    {
        return _CheckFramebufferStatus(target);
    }

    public override void Clear(int mask)
    {
        _Clear(mask);
    }

    public override void ClearColor(float red, float green, float blue, float alpha)
    {
        _ClearColor(red, green, blue, alpha);
    }

    public override void ClearDepthf(float depth)
    {
        _ClearDepthf(depth);
    }

    public override void ClearStencil(int s)
    {
        _ClearStencil(s);
    }

    public override void ColorMask(bool red, bool green, bool blue, bool alpha)
    {
        _ColorMask((byte)(red ? 1 : 0), (byte)(green ? 1 : 0), (byte)(blue ? 1 : 0), (byte)(alpha ? 1 : 0));
    }

    public override void CompileShader(uint shader)
    {
        _CompileShader(shader);
    }

    public override void CompressedTexImage2D(int target, int level, int internalformat, int width, int height, int border, ReadOnlySpan<byte> data)
    {
        fixed (byte* pdata = data)
        {
            _CompressedTexImage2D(target, level, internalformat, width, height, border, pdata);
        }
    }

    public override void CompressedTexSubImage2D(int target, int level, int xoffset, int yoffset, int width, int height, int format, ReadOnlySpan<byte> data)
    {
        fixed (byte* pdata = data)
        {
            _CompressedTexSubImage2D(target, level, xoffset, yoffset, width, height, format, pdata);
        }
    }

    public override void CopyTexImage2D(int target, int level, int internalformat, int x, int y, int width, int height, int border)
    {
        _CopyTexImage2D(target, level, internalformat, x, y, width, height, border);
    }

    public override void CopyTexSubImage2D(int target, int level, int xoffset, int yoffset, int x, int y, int width, int height)
    {
        _CopyTexSubImage2D(target, level, xoffset, yoffset, x, y, width, height);
    }

    public override uint CreateProgram()
    {
        return _CreateProgram();
    }

    public override uint CreateShader(int type)
    {
        return _CreateShader(type);
    }

    public override void CullFace(int mode)
    {
        _CullFace(mode);
    }

    public override void DeleteBuffer(uint name)
    {
        _DeleteBuffer(1, &name);
    }

    public override void DeleteFramebuffer(uint name)
    {
        _DeleteFramebuffer(1, &name);
    }

    public override void DeleteProgram(uint program)
    {
        _DeleteProgram(program);
    }

    public override void DeleteRenderbuffer(uint name)
    {
        _DeleteRenderbuffer(1, &name);
    }

    public override void DeleteShader(uint shader)
    {
        _DeleteShader(shader);
    }

    public override void DeleteTexture(uint name)
    {
        _DeleteTexture(1, &name);
    }

    public override void DepthFunc(int func)
    {
        _DepthFunc(func);
    }

    public override void DepthMask(bool flag)
    {
        _DepthMask((byte)(flag ? 1 : 0));
    }

    public override void DepthRangef(float zNear, float zFar)
    {
        _DepthRangef(zNear, zFar);
    }

    public override void DetachShader(uint program, uint shader)
    {
        _DetachShader(program, shader);
    }

    public override void Disable(int cap)
    {
        _Disable(cap);
    }

    public override void DisableVertexAttribArray(uint index)
    {
        _DisableVertexAttribArray(index);
    }

    public override void DrawArrays(int mode, int first, int count)
    {
        _DrawArrays(mode, first, count);
    }

    public override void DrawElements(int mode, int count, int type, nint offset)
    {
        _DrawElements(mode, count, type, offset);
    }

    public override void Enable(int cap)
    {
        _Enable(cap);
    }

    public override void EnableVertexAttribArray(uint index)
    {
        _EnableVertexAttribArray(index);
    }

    public override void Finish()
    {
        _Finish();
    }

    public override void Flush()
    {
        _Flush();
    }

    public override void FramebufferRenderbuffer(int target, int attachment, int renderbuffertarget, uint renderbuffer)
    {
        _FramebufferRenderbuffer(target, attachment, renderbuffertarget, renderbuffer);
    }

    public override void FramebufferTexture2D(int target, int attachment, int textarget, uint texture, int level)
    {
        _FramebufferTexture2D(target, attachment, textarget, texture, level);
    }

    public override void FrontFace(int mode)
    {
        _FrontFace(mode);
    }

    public override uint GenBuffer()
    {
        uint value;
        _GenBuffer(1, &value);
        return value;
    }

    public override uint GenFramebuffer()
    {
        uint value;
        _GenFramebuffer(1, &value);
        return value;
    }

    public override uint GenRenderbuffer()
    {
        uint value;
        _GenRenderbuffer(1, &value);
        return value;
    }

    public override uint GenTexture()
    {
        uint value;
        _GenTexture(1, &value);
        return value;
    }

    public override void GenerateMipmap(int target)
    {
        _GenerateMipmap(target);
    }

    public override int GetAttribLocation(uint program, string name)
    {
        fixed (byte* pname = Encoding.UTF8.GetBytes(name + "\0"))
        {
            return _GetAttribLocation(program, pname);
        }
    }

    public override void GetBooleanv(int pname, Span<byte> data)
    {
        fixed (byte* pdata = data)
        {
            _GetBooleanv(pname, pdata);
        }
    }

    public override int GetError()
    {
        return _GetError();
    }

    public override void GetFloatv(int pname, Span<float> data)
    {
        fixed (float* pdata = data)
        {
            _GetFloatv(pname, pdata);
        }
    }

    public override void GetFramebufferAttachmentParameteriv(int target, int attachment, int pname, Span<int> data)
    {
        fixed (int* pdata = data)
        {
            _GetFramebufferAttachmentParameteriv(target, attachment, pname, pdata);
        }
    }

    public override void GetIntegerv(int pname, Span<int> data)
    {
        fixed (int* pdata = data)
        {
            _GetIntegerv(pname, pdata);
        }
    }

    public override void GetProgramiv(uint program, int pname, Span<int> data)
    {
        fixed (int* pdata = data)
        {
            _GetProgramiv(program, pname, pdata);
        }
    }

    public override void GetRenderbufferParameteriv(int target, int pname, Span<int> data)
    {
        fixed (int* pdata = data)
        {
            _GetRenderbufferParameteriv(target, pname, pdata);
        }
    }

    public override void GetShaderiv(uint shader, int pname, Span<int> data)
    {
        fixed (int* pdata = data)
        {
            _GetShaderiv(shader, pname, pdata);
        }
    }

    public override void GetShaderPrecisionFormat(int shadertype, int precisiontype, Span<int> range, Span<int> precision)
    {
        fixed (int* prange = range)
        fixed (int* pprecision = precision)
        {
            _GetShaderPrecisionFormat(shadertype, precisiontype, prange, pprecision);
        }
    }

    public override void GetTexParameteriv(int target, int pname, Span<int> data)
    {
        fixed (int* pdata = data)
        {
            _GetTexParameteriv(target, pname, pdata);
        }
    }

    public override void GetTexParameterfv(int target, int pname, Span<float> data)
    {
        fixed (float* pdata = data)
        {
            _GetTexParameterfv(target, pname, pdata);
        }
    }

    public override void GetUniformfv(uint program, int location, Span<float> data)
    {
        fixed (float* pdata = data)
        {
            _GetUniformfv(program, location, pdata);
        }
    }

    public override void GetUniformiv(uint program, int location, Span<int> data)
    {
        fixed (int* pdata = data)
        {
            _GetUniformiv(program, location, pdata);
        }
    }

    public override int GetUniformLocation(uint program, string name)
    {
        fixed (byte* pname = Encoding.UTF8.GetBytes(name + "\0"))
        {
            return _GetUniformLocation(program, pname);
        }
    }

    public override void Hint(int target, int mode)
    {
        _Hint(target, mode);
    }

    public override bool IsEnabled(int cap)
    {
        return _IsEnabled(cap) != 0;
    }

    public override void LineWidth(float width)
    {
        _LineWidth(width);
    }

    public override void LinkProgram(uint program)
    {
        _LinkProgram(program);
    }

    public override void PixelStorei(int pname, int param)
    {
        _PixelStorei(pname, param);
    }

    public override void PolygonOffset(float factor, float units)
    {
        _PolygonOffset(factor, units);
    }

    public override void ReadPixels(int x, int y, int width, int height, int format, int type, Span<byte> data)
    {
        fixed (byte* pdata = data)
        {
            _ReadPixels(x, y, width, height, format, type, pdata);
        }
    }

    public override void RenderbufferStorage(int target, int internalformat, int width, int height)
    {
        _RenderbufferStorage(target, internalformat, width, height);
    }

    public override void SampleCoverage(float value, bool invert)
    {
        _SampleCoverage(value, (byte)(invert ? 1 : 0));
    }

    public override void Scissor(int x, int y, int width, int height)
    {
        _Scissor(x, y, width, height);
    }

    public override void StencilFunc(int func, int reference, uint mask)
    {
        _StencilFunc(func, reference, mask);
    }

    public override void StencilFuncSeparate(int face, int func, int reference, uint mask)
    {
        _StencilFuncSeparate(face, func, reference, mask);
    }

    public override void StencilMask(uint mask)
    {
        _StencilMask(mask);
    }

    public override void StencilMaskSeparate(int face, uint mask)
    {
        _StencilMaskSeparate(face, mask);
    }

    public override void StencilOp(int fail, int zfail, int zpass)
    {
        _StencilOp(fail, zfail, zpass);
    }

    public override void StencilOpSeparate(int face, int fail, int zfail, int zpass)
    {
        _StencilOpSeparate(face, fail, zfail, zpass);
    }

    public override void TexImage2D(int target, int level, int internalformat, int width, int height, int border, int format, int type, ReadOnlySpan<byte> pixels)
    {
        fixed (byte* ppixels = pixels)
        {
            _TexImage2D(target, level, internalformat, width, height, border, format, type, ppixels);
        }
    }

    public override void TexParameterf(int target, int pname, float param)
    {
        _TexParameterf(target, pname, param);
    }

    public override void TexParameteri(int target, int pname, int param)
    {
        _TexParameteri(target, pname, param);
    }

    public override void TexSubImage2D(int target, int level, int xoffset, int yoffset, int width, int height, int format, int type, ReadOnlySpan<byte> pixels)
    {
        fixed (byte* ppixels = pixels)
        {
            _TexSubImage2D(target, level, xoffset, yoffset, width, height, format, type, ppixels);
        }
    }

    public override void Uniform1fv(int location, int count, ReadOnlySpan<float> value)
    {
        fixed (float* pvalue = value)
        {
            _Uniform1fv(location, count, pvalue);
        }
    }

    public override void Uniform2fv(int location, int count, ReadOnlySpan<float> value)
    {
        fixed (float* pvalue = value)
        {
            _Uniform2fv(location, count, pvalue);
        }
    }

    public override void Uniform3fv(int location, int count, ReadOnlySpan<float> value)
    {
        fixed (float* pvalue = value)
        {
            _Uniform3fv(location, count, pvalue);
        }
    }

    public override void Uniform4fv(int location, int count, ReadOnlySpan<float> value)
    {
        fixed (float* pvalue = value)
        {
            _Uniform4fv(location, count, pvalue);
        }
    }

    public override void Uniform1iv(int location, int count, ReadOnlySpan<int> value)
    {
        fixed (int* pvalue = value)
        {
            _Uniform1iv(location, count, pvalue);
        }
    }

    public override void Uniform2iv(int location, int count, ReadOnlySpan<int> value)
    {
        fixed (int* pvalue = value)
        {
            _Uniform2iv(location, count, pvalue);
        }
    }

    public override void Uniform3iv(int location, int count, ReadOnlySpan<int> value)
    {
        fixed (int* pvalue = value)
        {
            _Uniform3iv(location, count, pvalue);
        }
    }

    public override void Uniform4iv(int location, int count, ReadOnlySpan<int> value)
    {
        fixed (int* pvalue = value)
        {
            _Uniform4iv(location, count, pvalue);
        }
    }

    public override void UniformMatrix2fv(int location, int count, bool transpose, ReadOnlySpan<float> value)
    {
        fixed (float* pvalue = value)
        {
            _UniformMatrix2fv(location, count, (byte)(transpose ? 1 : 0), pvalue);
        }
    }

    public override void UniformMatrix3fv(int location, int count, bool transpose, ReadOnlySpan<float> value)
    {
        fixed (float* pvalue = value)
        {
            _UniformMatrix3fv(location, count, (byte)(transpose ? 1 : 0), pvalue);
        }
    }

    public override void UniformMatrix4fv(int location, int count, bool transpose, ReadOnlySpan<float> value)
    {
        fixed (float* pvalue = value)
        {
            _UniformMatrix4fv(location, count, (byte)(transpose ? 1 : 0), pvalue);
        }
    }

    public override void UseProgram(uint program)
    {
        _UseProgram(program);
    }

    public override void ValidateProgram(uint program)
    {
        _ValidateProgram(program);
    }

    public override void VertexAttrib1fv(uint index, ReadOnlySpan<float> values)
    {
        fixed (float* pvalues = values)
        {
            _VertexAttrib1fv(index, pvalues);
        }
    }

    public override void VertexAttrib2fv(uint index, ReadOnlySpan<float> values)
    {
        fixed (float* pvalues = values)
        {
            _VertexAttrib2fv(index, pvalues);
        }
    }

    public override void VertexAttrib3fv(uint index, ReadOnlySpan<float> values)
    {
        fixed (float* pvalues = values)
        {
            _VertexAttrib3fv(index, pvalues);
        }
    }

    public override void VertexAttrib4fv(uint index, ReadOnlySpan<float> values)
    {
        fixed (float* pvalues = values)
        {
            _VertexAttrib4fv(index, pvalues);
        }
    }

    public override void VertexAttribPointer(uint index, int size, int type, bool normalized, int stride, nint offset)
    {
        _VertexAttribPointer(index, size, type, (byte)(normalized ? 1 : 0), stride, offset);
    }

    public override void Viewport(int x, int y, int width, int height)
    {
        _Viewport(x, y, width, height);
    }

    public override void DrawArraysInstanced(int mode, int first, int count, int primcount)
    {
        if (_DrawArraysInstanced == null)
        {
            throw new NotSupportedException("glDrawArraysInstanced");
        }

        _DrawArraysInstanced(mode, first, count, primcount);
    }

    public override void DrawElementsInstanced(int mode, int count, int type, nint offset, int primcount)
    {
        if (_DrawElementsInstanced == null)
        {
            throw new NotSupportedException("glDrawElementsInstanced");
        }

        _DrawElementsInstanced(mode, count, type, offset, primcount);
    }

    public override void VertexAttribDivisor(uint index, uint divisor)
    {
        if (_VertexAttribDivisor == null)
        {
            throw new NotSupportedException("glVertexAttribDivisor");
        }

        _VertexAttribDivisor(index, divisor);
    }
}
