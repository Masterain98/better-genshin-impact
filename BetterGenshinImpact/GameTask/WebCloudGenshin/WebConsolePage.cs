using System;
using System.IO;

namespace BetterGenshinImpact.GameTask.WebCloudGenshin;

/// <summary>读取随单文件发布嵌入的网页云控制台资源。</summary>
public static class WebConsolePage
{
    private const string ResourcePrefix = "BetterGenshinImpact.GameTask.WebCloudGenshin.WebConsole.";

    public static string Html { get; } = ReadText("console.html");

    public static byte[] ReadBytes(string fileName)
    {
        using var stream = typeof(WebConsolePage).Assembly.GetManifestResourceStream(ResourcePrefix + fileName)
                           ?? throw new InvalidOperationException($"找不到网页控制台嵌入资源：{fileName}");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static string ReadText(string fileName)
    {
        using var stream = typeof(WebConsolePage).Assembly.GetManifestResourceStream(ResourcePrefix + fileName)
                           ?? throw new InvalidOperationException($"找不到网页控制台嵌入资源：{fileName}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
