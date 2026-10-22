using System.Text;
using Brutal.ShaderCApi;

namespace Apoapsis.Render;

/// <summary>
/// Compilation GLSL → SPIR-V au lancement, via le compilateur officiel BRUTAL
/// (le paquet Ahwoo.Brutal.ShaderC embarque shaderc, plus de P/Invoke maison).
/// </summary>
public static class ShaderCompiler
{
    /// <summary>Compile un fichier .vert/.frag/.comp en bytecode SPIR-V.</summary>
    /// <exception cref="ShaderException">Le compilateur lève une exception typée en cas d'erreur.</exception>
    public static unsafe byte[] CompileToSpirV(string path, ShaderKind kind)
    {
        var source = File.ReadAllBytes(path);

        // RefString8 attend des UTF-8 null-terminés : on prépare les octets nous-mêmes
        // (les API publiques n'acceptent pas de string).
        Span<byte> inputBytes = new byte[Encoding.UTF8.GetByteCount(path) + 1];
        var inputLength = Encoding.UTF8.GetBytes(path, inputBytes);
        var inputFile = inputBytes[..(inputLength + 1)]; // inclut le \0 final
        ReadOnlySpan<byte> entry = "main\0"u8;

        using var compiler = ShaderC.CreateCompiler();
        using var options = ShaderC.CreateCompilerOptions();
        using var result = compiler.Compile(source, kind, inputFile, entry, options);

        var length = checked((int)result.GetLength().Value);
        var spirV = new byte[length];
        new ReadOnlySpan<byte>(result.GetBytes(), length).CopyTo(spirV);
        return spirV;
    }
}
