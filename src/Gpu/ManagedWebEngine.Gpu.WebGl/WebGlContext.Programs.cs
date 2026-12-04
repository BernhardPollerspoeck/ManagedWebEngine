namespace ManagedWebEngine.Gpu.WebGl;

/// <summary>Shaders, programs and uniforms: the GLSL ES checks before compiling, a program's active uniforms and attributes.</summary>
internal sealed partial class WebGlContext
{
    private GlProgram? _program;

    public void ShaderSource(IWebGlObject? value, string source)
    {
        if (Begin() && Check<GlShader>(value, "shaderSource", out var shader, allowNull: false))
        {
            shader!.Source = source;
        }
    }

    public void CompileShader(IWebGlObject? value)
    {
        if (!Begin() || !Check<GlShader>(value, "compileShader", out var shader, allowNull: false))
        {
            return;
        }

        if (GlslValidator.Validate(shader!.Source, _enabledExtensions, _webgl2) is { } log)
        {
            shader.Compiled = false;
            shader.Log = log;
            return;
        }

        _gl.ShaderSource(shader.Name, shader.Source);
        _gl.CompileShader(shader.Name);
        Span<int> status = stackalloc int[1];
        _gl.GetShaderiv(shader.Name, Gl.CompileStatus, status);
        shader.Compiled = status[0] != 0;
        shader.Log = _gl.GetShaderInfoLog(shader.Name);
    }

    public object? GetShaderParameter(IWebGlObject? value, int pname)
    {
        if (!Begin() || !Check<GlShader>(value, "getShaderParameter", out var shader, allowNull: false))
        {
            return null;
        }

        return pname switch
        {
            Gl.ShaderType => shader!.Type,
            Gl.CompileStatus => shader!.Compiled,
            Gl.DeleteStatus => shader!.Deleted,
            _ => Invalid(Gl.InvalidEnum, "getShaderParameter", "invalid parameter name"),
        };
    }

    public string? GetShaderInfoLog(IWebGlObject? value) =>
        Begin() && Check<GlShader>(value, "getShaderInfoLog", out var shader, allowNull: false) ? shader!.Log : null;

    public string? GetShaderSource(IWebGlObject? value) =>
        Begin() && Check<GlShader>(value, "getShaderSource", out var shader, allowNull: false) ? shader!.Source : null;

    public WebGlShaderPrecisionFormat? GetShaderPrecisionFormat(int shaderType, int precisionType)
    {
        if (!Begin())
        {
            return null;
        }

        if (shaderType is not (Gl.VertexShader or Gl.FragmentShader) || precisionType is < Gl.LowFloat or > Gl.HighInt)
        {
            Fail(Gl.InvalidEnum, "getShaderPrecisionFormat", "invalid shader or precision type");
            return null;
        }

        Span<int> range = stackalloc int[2];
        Span<int> precision = stackalloc int[1];
        _gl.GetShaderPrecisionFormat(shaderType, precisionType, range, precision);
        return new WebGlShaderPrecisionFormat(range[0], range[1], precision[0]);
    }

    public void AttachShader(IWebGlObject? programValue, IWebGlObject? shaderValue)
    {
        if (!Begin() || !Check<GlProgram>(programValue, "attachShader", out var program, allowNull: false)
            || !Check<GlShader>(shaderValue, "attachShader", out var shader, allowNull: false))
        {
            return;
        }

        if (program!.Shaders.Any(s => s == shader || s.Type == shader!.Type))
        {
            Fail(Gl.InvalidOperation, "attachShader", "shader attachment already has shader");
            return;
        }

        program.Shaders.Add(shader!);
        _gl.AttachShader(program.Name, shader!.Name);
    }

    public void DetachShader(IWebGlObject? programValue, IWebGlObject? shaderValue)
    {
        if (!Begin() || !Check<GlProgram>(programValue, "detachShader", out var program, allowNull: false)
            || !Check<GlShader>(shaderValue, "detachShader", out var shader, allowNull: false))
        {
            return;
        }

        if (!program!.Shaders.Remove(shader!))
        {
            Fail(Gl.InvalidOperation, "detachShader", "shader not attached");
            return;
        }

        _gl.DetachShader(program.Name, shader!.Name);
    }

    public IReadOnlyList<IWebGlObject>? GetAttachedShaders(IWebGlObject? value) =>
        Begin() && Check<GlProgram>(value, "getAttachedShaders", out var program, allowNull: false) ? [.. program!.Shaders] : null;

    public void BindAttribLocation(IWebGlObject? value, int index, string name)
    {
        if (!Begin() || !Check<GlProgram>(value, "bindAttribLocation", out var program, allowNull: false))
        {
            return;
        }

        if (index < 0 || index >= _maxVertexAttribs)
        {
            Fail(Gl.InvalidValue, "bindAttribLocation", "index out of range");
            return;
        }

        if (name.StartsWith("webgl_", StringComparison.Ordinal) || name.StartsWith("_webgl_", StringComparison.Ordinal)
            || name.StartsWith("gl_", StringComparison.Ordinal))
        {
            Fail(Gl.InvalidOperation, "bindAttribLocation", "reserved prefix");
            return;
        }

        if (name.Length > GlslValidator.MaxIdentifierLength)
        {
            Fail(Gl.InvalidValue, "bindAttribLocation", "name too long");
            return;
        }

        _gl.BindAttribLocation(program!.Name, (uint)index, name);
    }

    public void LinkProgram(IWebGlObject? value)
    {
        if (!Begin() || !Check<GlProgram>(value, "linkProgram", out var program, allowNull: false))
        {
            return;
        }

        if (_webgl2 && CurrentTransformFeedback.Active && CurrentTransformFeedback.Program == program)
        {
            Fail(Gl.InvalidOperation, "linkProgram", "program is used by the active transform feedback");
            return;
        }

        program!.Linked = false;
        program.AttribLocations.Clear();
        program.Uniforms.Clear();
        program.UniformBlocks.Clear();
        program.TransformFeedbackVaryingCount = 0;
        if (program.Shaders.Count != 2 || program.Shaders.Any(s => !s.Compiled))
        {
            program.Log = program.Shaders.Count != 2 ? "Missing shader." : "Attached shader is not compiled.";
            return;
        }

        _gl.LinkProgram(program.Name);
        Span<int> status = stackalloc int[1];
        _gl.GetProgramiv(program.Name, Gl.LinkStatus, status);
        program.Log = _gl.GetProgramInfoLog(program.Name);
        if (status[0] == 0)
        {
            return;
        }

        program.Linked = true;
        program.LinkCount++;
        ReadProgramInterface2(program);
        _gl.GetProgramiv(program.Name, Gl.ActiveAttributes, status);
        for (var i = 0u; i < status[0]; i++)
        {
            if (_gl.GetActiveAttrib(program.Name, i) is { } attrib && !attrib.Name.StartsWith("gl_", StringComparison.Ordinal))
            {
                var location = _gl.GetAttribLocation(program.Name, attrib.Name);
                if (location >= 0)
                {
                    program.AttribLocations.Add(location);
                }
            }
        }

        _gl.GetProgramiv(program.Name, Gl.ActiveUniforms, status);
        for (var i = 0u; i < status[0]; i++)
        {
            if (_gl.GetActiveUniform(program.Name, i) is not { } uniform || uniform.Name.StartsWith("gl_", StringComparison.Ordinal))
            {
                continue;
            }

            var isArray = uniform.Name.EndsWith("[0]", StringComparison.Ordinal);
            var baseName = isArray ? uniform.Name[..^3] : uniform.Name;
            for (var element = 0; element < (isArray ? uniform.Size : 1); element++)
            {
                var name = isArray ? $"{baseName}[{element}]" : baseName;
                var location = _gl.GetUniformLocation(program.Name, name);
                if (location < 0)
                {
                    continue;
                }

                var entry = new GlUniform(location, uniform.Type, isArray ? uniform.Size - element : 1, isArray);
                program.Uniforms[name] = entry;
                if (element == 0 && isArray)
                {
                    program.Uniforms[baseName] = entry;
                }
            }
        }
    }

    public void ValidateProgram(IWebGlObject? value)
    {
        if (Begin() && Check<GlProgram>(value, "validateProgram", out var program, allowNull: false))
        {
            _gl.ValidateProgram(program!.Name);
        }
    }

    public void UseProgram(IWebGlObject? value)
    {
        if (!Begin() || !Check<GlProgram>(value, "useProgram", out var program))
        {
            return;
        }

        if (program is { Linked: false })
        {
            Fail(Gl.InvalidOperation, "useProgram", "program not valid");
            return;
        }

        if (TransformFeedbackRunning)
        {
            Fail(Gl.InvalidOperation, "useProgram", "transform feedback is active and not paused");
            return;
        }

        _program = program;
        _gl.UseProgram(program?.Name ?? 0);
    }

    public object? GetProgramParameter(IWebGlObject? value, int pname)
    {
        if (!Begin() || !Check<GlProgram>(value, "getProgramParameter", out var program, allowNull: false))
        {
            return null;
        }

        switch (pname)
        {
            case Gl.DeleteStatus:
                return program!.Deleted;
            case Gl.LinkStatus:
                return program!.Linked;
            case Gl.AttachedShaders:
                return program!.Shaders.Count;
            case Gl.ValidateStatus:
                Span<int> status = stackalloc int[1];
                _gl.GetProgramiv(program!.Name, pname, status);
                return status[0] != 0;
            case Gl.ActiveAttributes or Gl.ActiveUniforms:
                if (!program!.Linked)
                {
                    return 0;
                }

                Span<int> count = stackalloc int[1];
                _gl.GetProgramiv(program.Name, pname, count);
                return count[0];
            case Gl.ActiveUniformBlocks when _webgl2:
                return program!.Linked ? program.UniformBlocks.Count : 0;
            case Gl.TransformFeedbackVaryings when _webgl2:
                return program!.Linked ? program.TransformFeedbackVaryingCount : 0;
            case Gl.TransformFeedbackBufferMode when _webgl2:
                return program!.TransformFeedbackBufferMode;
            default:
                return Invalid(Gl.InvalidEnum, "getProgramParameter", "invalid parameter name");
        }
    }

    public string? GetProgramInfoLog(IWebGlObject? value) =>
        Begin() && Check<GlProgram>(value, "getProgramInfoLog", out var program, allowNull: false) ? program!.Log : null;

    public WebGlActiveInfo? GetActiveAttrib(IWebGlObject? value, int index) => ActiveInfo(value, index, attrib: true);

    public WebGlActiveInfo? GetActiveUniform(IWebGlObject? value, int index) => ActiveInfo(value, index, attrib: false);

    private WebGlActiveInfo? ActiveInfo(IWebGlObject? value, int index, bool attrib)
    {
        var function = attrib ? "getActiveAttrib" : "getActiveUniform";
        if (!Begin() || !Check<GlProgram>(value, function, out var program, allowNull: false))
        {
            return null;
        }

        var info = index < 0 ? null : attrib ? _gl.GetActiveAttrib(program!.Name, (uint)index) : _gl.GetActiveUniform(program!.Name, (uint)index);
        if (info is not { } found)
        {
            Fail(Gl.InvalidValue, function, "index out of range");
            return null;
        }

        return new WebGlActiveInfo(found.Size, found.Type, found.Name);
    }

    public int GetAttribLocation(IWebGlObject? value, string name)
    {
        if (!Begin() || !Check<GlProgram>(value, "getAttribLocation", out var program, allowNull: false))
        {
            return -1;
        }

        if (!program!.Linked)
        {
            Fail(Gl.InvalidOperation, "getAttribLocation", "program not linked");
            return -1;
        }

        return name.StartsWith("webgl_", StringComparison.Ordinal) || name.StartsWith("_webgl_", StringComparison.Ordinal)
            || name.Length > GlslValidator.MaxIdentifierLength
            ? -1
            : _gl.GetAttribLocation(program.Name, name);
    }

    public IWebGlObject? GetUniformLocation(IWebGlObject? value, string name)
    {
        if (!Begin() || !Check<GlProgram>(value, "getUniformLocation", out var program, allowNull: false))
        {
            return null;
        }

        if (!program!.Linked)
        {
            Fail(Gl.InvalidOperation, "getUniformLocation", "program not linked");
            return null;
        }

        return program.Uniforms.TryGetValue(name, out var uniform)
            ? new GlUniformLocation(this, _generation, program, program.LinkCount, uniform)
            : null;
    }

    public object? GetUniform(IWebGlObject? programValue, IWebGlObject? locationValue)
    {
        if (!Begin() || !Check<GlProgram>(programValue, "getUniform", out var program, allowNull: false)
            || !Check<GlUniformLocation>(locationValue, "getUniform", out var location, allowNull: false))
        {
            return null;
        }

        if (location!.Program != program || location.LinkCount != program!.LinkCount)
        {
            return Invalid(Gl.InvalidOperation, "getUniform", "location is not from the program");
        }

        var (kind, components) = UniformShape(location.Uniform.Type);
        if (kind == 'f' || kind == 'm')
        {
            Span<float> values = stackalloc float[16];
            _gl.GetUniformfv(program.Name, location.Uniform.Location, values);
            return components == 1 ? values[0] : values[..components].ToArray();
        }

        if (kind == 'u')
        {
            Span<uint> uints = stackalloc uint[4];
            _gl.GetUniformuiv(program.Name, location.Uniform.Location, uints);
            return components == 1 ? uints[0] : uints[..components].ToArray();
        }

        Span<int> ints = stackalloc int[4];
        _gl.GetUniformiv(program.Name, location.Uniform.Location, ints);
        if (kind == 'b')
        {
            return components == 1 ? ints[0] != 0 : ints[..components].ToArray().Select(v => v != 0).ToArray();
        }

        return components == 1 ? ints[0] : ints[..components].ToArray();
    }

    // f: float vector, m: matrix, i: int vector, b: bool vector, s: sampler; and the number of values.
    private static (char Kind, int Components) UniformShape(int type) => type switch
    {
        Gl.Float => ('f', 1),
        Gl.FloatVec2 => ('f', 2),
        Gl.FloatVec3 => ('f', 3),
        Gl.FloatVec4 => ('f', 4),
        Gl.Int => ('i', 1),
        Gl.IntVec2 => ('i', 2),
        Gl.IntVec3 => ('i', 3),
        Gl.IntVec4 => ('i', 4),
        Gl.Bool => ('b', 1),
        Gl.BoolVec2 => ('b', 2),
        Gl.BoolVec3 => ('b', 3),
        Gl.BoolVec4 => ('b', 4),
        Gl.FloatMat2 => ('m', 4),
        Gl.FloatMat3 => ('m', 9),
        Gl.FloatMat4 => ('m', 16),
        Gl.UnsignedInt => ('u', 1),
        Gl.UnsignedIntVec2 => ('u', 2),
        Gl.UnsignedIntVec3 => ('u', 3),
        Gl.UnsignedIntVec4 => ('u', 4),
        Gl.FloatMat2x3 or Gl.FloatMat3x2 => ('m', 6),
        Gl.FloatMat2x4 or Gl.FloatMat4x2 => ('m', 8),
        Gl.FloatMat3x4 or Gl.FloatMat4x3 => ('m', 12),
        _ => ('s', 1),
    };

    // The common checks of the uniform calls: the location belongs to the program in use, the type and count fit.
    private GlUniformLocation? CheckUniform(string function, IWebGlObject? value, char kind, int components, int length)
    {
        if (!Begin() || value is null || !Check<GlUniformLocation>(value, function, out var location))
        {
            return null;
        }

        if (_program is null || location!.Program != _program || location.LinkCount != _program.LinkCount)
        {
            Fail(Gl.InvalidOperation, function, "location is not from current program");
            return null;
        }

        if (length == 0 || length % components != 0)
        {
            Fail(Gl.InvalidValue, function, "invalid size");
            return null;
        }

        var (uniformKind, uniformComponents) = UniformShape(location.Uniform.Type);
        var fits = uniformComponents == components && kind switch
        {
            'f' => uniformKind is 'f' or 'b',
            'i' => uniformKind is 'i' or 'b' or 's',
            'u' => uniformKind is 'u' or 'b',
            _ => uniformKind == 'm',
        };
        if (!fits)
        {
            Fail(Gl.InvalidOperation, function, "wrong uniform function for type");
            return null;
        }

        if (length / components > 1 && !location.Uniform.IsArray)
        {
            Fail(Gl.InvalidOperation, function, "count > 1 for non-array uniform");
            return null;
        }

        return location;
    }

    public void Uniformf(IWebGlObject? value, int components, ReadOnlySpan<float> values)
    {
        var function = $"uniform{components}f";
        if (CheckUniform(function, value, 'f', components, values.Length) is not { } location)
        {
            return;
        }

        var count = Math.Min(values.Length / components, location.Uniform.ArraySize);
        var data = values[..(count * components)];
        switch (components)
        {
            case 1:
                _gl.Uniform1fv(location.Uniform.Location, count, data);
                break;
            case 2:
                _gl.Uniform2fv(location.Uniform.Location, count, data);
                break;
            case 3:
                _gl.Uniform3fv(location.Uniform.Location, count, data);
                break;
            default:
                _gl.Uniform4fv(location.Uniform.Location, count, data);
                break;
        }
    }

    public void Uniformi(IWebGlObject? value, int components, ReadOnlySpan<int> values)
    {
        var function = $"uniform{components}i";
        if (CheckUniform(function, value, 'i', components, values.Length) is not { } location)
        {
            return;
        }

        var count = Math.Min(values.Length / components, location.Uniform.ArraySize);
        var data = values[..(count * components)];
        if (UniformShape(location.Uniform.Type).Kind == 's')
        {
            foreach (var unit in data)
            {
                if (unit < 0 || unit >= _maxTextureUnits)
                {
                    Fail(Gl.InvalidValue, function, "invalid sampler unit");
                    return;
                }
            }
        }

        switch (components)
        {
            case 1:
                _gl.Uniform1iv(location.Uniform.Location, count, data);
                break;
            case 2:
                _gl.Uniform2iv(location.Uniform.Location, count, data);
                break;
            case 3:
                _gl.Uniform3iv(location.Uniform.Location, count, data);
                break;
            default:
                _gl.Uniform4iv(location.Uniform.Location, count, data);
                break;
        }
    }

    public void UniformMatrix(IWebGlObject? value, int dimension, bool transpose, ReadOnlySpan<float> values)
    {
        if (_webgl2)
        {
            // WebGL 2 takes transpose and checks the exact matrix type.
            UniformMatrix(value, dimension, dimension, transpose, values);
            return;
        }

        var function = $"uniformMatrix{dimension}fv";
        if (CheckUniform(function, value, 'm', dimension * dimension, values.Length) is not { } location)
        {
            return;
        }

        if (transpose)
        {
            Fail(Gl.InvalidValue, function, "transpose not FALSE");
            return;
        }

        var count = Math.Min(values.Length / (dimension * dimension), location.Uniform.ArraySize);
        var data = values[..(count * dimension * dimension)];
        switch (dimension)
        {
            case 2:
                _gl.UniformMatrix2fv(location.Uniform.Location, count, false, data);
                break;
            case 3:
                _gl.UniformMatrix3fv(location.Uniform.Location, count, false, data);
                break;
            default:
                _gl.UniformMatrix4fv(location.Uniform.Location, count, false, data);
                break;
        }
    }
}
