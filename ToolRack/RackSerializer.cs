using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Serialization;
using StardewValley;

namespace ToolRack;

/// <summary>写进玩家 modData 的存档结构，只包含工具栏里的工具（当前工具本身留在背包里，由游戏原生存档）。</summary>
[XmlRoot("ToolRack")]
public sealed class RackSaveData
{
    public int Version { get; set; } = 1;

    [XmlArray("Tools")]
    [XmlArrayItem("Tool")]
    public List<Tool>? Tools { get; set; }
}

/// <summary>用游戏自带的 XmlSerializer 规则读写 Tool（和原版存档同一套 XML 序列化）。</summary>
internal static class RackSerializer
{
    private static readonly XmlSerializer Serializer = new(typeof(RackSaveData));

    public static string? TrySerialize(List<Tool> tools, out string? error)
    {
        error = null;
        try
        {
            var data = new RackSaveData { Tools = tools };
            var sb = new StringBuilder(1024);
            var settings = new XmlWriterSettings
            {
                Indent = false,
                OmitXmlDeclaration = true,
                NewLineHandling = NewLineHandling.None,
            };
            using (var writer = XmlWriter.Create(sb, settings))
            {
                Serializer.Serialize(writer, data);
            }
            return sb.ToString();
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ": " + ex.Message;
            return null;
        }
    }

    public static List<Tool>? TryDeserialize(string xml, out string? error)
    {
        error = null;
        try
        {
            using var reader = new StringReader(xml);
            var data = (RackSaveData?)Serializer.Deserialize(reader);
            return data?.Tools ?? new List<Tool>();
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ": " + ex.Message;
            return null;
        }
    }
}
