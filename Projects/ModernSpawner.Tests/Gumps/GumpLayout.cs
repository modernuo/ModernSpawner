using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Server.Gumps;

namespace Server.Engines.ModernSpawner.Tests.Gumps;

/// <summary>
/// One element of a compiled gump layout: its command name, its integer arguments and, where the
/// command has one, the box it occupies. A point element (label, button, picture) has no width or
/// height here because its size comes from client art the tests do not have.
/// </summary>
public sealed record GumpElement(string Name, int Page, int[] Args, string Text, int X, int Y, int Width, int Height)
{
    public bool HasBox => Width > 0 || Height > 0;
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public override string ToString()
    {
        var box = HasBox ? $"[{X},{Y} {Width}x{Height}]" : $"({X},{Y})";
        var text = Text == null ? "" : $" \"{(Text.Length > 60 ? Text[..57] + "..." : Text)}\"";
        return $"p{Page} {Name,-16} {box}{text}";
    }
}

/// <summary>
/// A gump compiled the way the server sends it (the 0xDD packet) and read back the way a client
/// reads it: inflate the layout and strings sections, then split the layout into elements. Checking
/// the decoded packet rather than builder state means the tests see exactly what a client sees.
/// </summary>
public sealed class GumpLayout
{
    // 0xDD + length(2) + serial(4) + type id(4) + x(4) + y(4)
    private const int HeaderLength = 19;

    public string TypeName { get; }
    public string RawLayout { get; }
    public IReadOnlyList<string> Strings { get; }
    public IReadOnlyList<GumpElement> Elements { get; }
    public int PacketLength { get; }

    private GumpLayout(string typeName, string rawLayout, List<string> strings, List<GumpElement> elements, int packetLength)
    {
        TypeName = typeName;
        RawLayout = rawLayout;
        Strings = strings;
        Elements = elements;
        PacketLength = packetLength;
    }

    public static GumpLayout Compile(BaseGump gump)
    {
        var buffer = GC.AllocateUninitializedArray<byte>(0x10000);
        var writer = new SpanWriter(buffer);
        gump.Compile(ref writer);
        var packet = writer.Span.ToArray();
        writer.Dispose();

        if (packet[0] != 0xDD)
        {
            throw new InvalidDataException($"{gump.GetType().Name} compiled to packet 0x{packet[0]:X2}, expected 0xDD");
        }

        var offset = HeaderLength;
        var layoutBytes = ReadPacked(packet, ref offset);
        var stringCount = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(offset));
        offset += 4;
        var stringsBytes = ReadPacked(packet, ref offset);

        var strings = new List<string>(stringCount);
        var pos = 0;
        for (var i = 0; i < stringCount; i++)
        {
            var length = BinaryPrimitives.ReadUInt16BigEndian(stringsBytes.AsSpan(pos));
            pos += 2;
            strings.Add(Encoding.BigEndianUnicode.GetString(stringsBytes, pos, length * 2));
            pos += length * 2;
        }

        var raw = Encoding.ASCII.GetString(layoutBytes).TrimEnd('\0');
        return new GumpLayout(gump.GetType().Name, raw, strings, Parse(raw, strings), packet.Length);
    }

    private static byte[] ReadPacked(byte[] packet, ref int offset)
    {
        var sectionLength = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(offset));
        offset += 4;
        if (sectionLength == 0)
        {
            return [];
        }

        var inflatedLength = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(offset));
        var packedLength = sectionLength - 4;
        using var input = new MemoryStream(packet, offset + 4, packedLength);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        var inflated = new byte[inflatedLength];
        zlib.ReadExactly(inflated);
        offset += sectionLength;
        return inflated;
    }

    private static List<GumpElement> Parse(string raw, List<string> strings)
    {
        var elements = new List<GumpElement>();
        var page = 0;
        var start = 0;

        while ((start = raw.IndexOf('{', start)) >= 0)
        {
            var end = raw.IndexOf('}', start);
            var body = raw.AsSpan(start + 1, end - start - 1).Trim().ToString();
            start = end + 1;

            // xmfhtmltok carries an @-delimited argument string that may contain spaces.
            var at = body.IndexOf('@');
            var tokens = (at >= 0 ? body[..at] : body).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var name = tokens[0];
            var args = new int[tokens.Length - 1];
            for (var i = 1; i < tokens.Length; i++)
            {
                // Hue suffixes (gumppic x y id hue=N) and the like are not numeric.
                var token = tokens[i];
                var eq = token.IndexOf('=');
                int.TryParse(eq >= 0 ? token[(eq + 1)..] : token, out args[i - 1]);
            }

            if (name == "page")
            {
                page = args[0];
                elements.Add(new GumpElement(name, page, args, null, 0, 0, 0, 0));
                continue;
            }

            string Str(int index) => index >= 0 && index < strings.Count ? strings[index] : null;

            var element = name switch
            {
                "resizepic"         => new GumpElement(name, page, args, null, args[0], args[1], args[3], args[4]),
                "gumppictiled"      => new GumpElement(name, page, args, null, args[0], args[1], args[2], args[3]),
                "checkertrans"      => new GumpElement(name, page, args, null, args[0], args[1], args[2], args[3]),
                "htmlgump"          => new GumpElement(name, page, args, Str(args[4]), args[0], args[1], args[2], args[3]),
                "xmfhtmlgump"       => new GumpElement(name, page, args, $"#{args[4]}", args[0], args[1], args[2], args[3]),
                "xmfhtmlgumpcolor"  => new GumpElement(name, page, args, $"#{args[4]}", args[0], args[1], args[2], args[3]),
                "xmfhtmltok"        => new GumpElement(name, page, args, $"#{args[7]}", args[0], args[1], args[2], args[3]),
                "croppedtext"       => new GumpElement(name, page, args, Str(args[5]), args[0], args[1], args[2], args[3]),
                "textentry"         => new GumpElement(name, page, args, Str(args[6]), args[0], args[1], args[2], args[3]),
                "textentrylimited"  => new GumpElement(name, page, args, Str(args[6]), args[0], args[1], args[2], args[3]),
                "text"              => new GumpElement(name, page, args, Str(args[3]), args[0], args[1], 0, 0),
                "button" or "buttontileart" or "checkbox" or "radio" or "gumppic" or "gumppicphoenix"
                    or "tilepic" or "tilepichue" or "itemproperty" or "sprite"
                    => new GumpElement(name, page, args, null, args.Length > 0 ? args[0] : 0, args.Length > 1 ? args[1] : 0, 0, 0),
                _ => new GumpElement(name, page, args, null, 0, 0, 0, 0)
            };
            elements.Add(element);
        }

        return elements;
    }

    /// <summary>
    /// The gump's frame: the first background on page 0. Every gump here draws one first.
    /// </summary>
    public GumpElement Frame
    {
        get
        {
            foreach (var e in Elements)
            {
                if (e.Name == "resizepic" && e.Page == 0)
                {
                    return e;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Structural problems a client would show: elements outside the frame, reply ids that collide,
    /// page buttons to pages that do not exist, pages with nothing on them. An empty list is a pass.
    /// </summary>
    public List<string> FindProblems()
    {
        var problems = new List<string>();
        var frame = Frame;
        if (frame == null)
        {
            problems.Add("no page-0 background to act as the frame");
            return problems;
        }

        // A point element's art is at least this big; an origin closer than this to the right or
        // bottom edge draws over the frame.
        const int pointMargin = 8;

        var replyButtons = new Dictionary<int, GumpElement>();
        var entryIds = new Dictionary<int, GumpElement>();
        var pagesDeclared = new HashSet<int>();
        var pagesWithContent = new HashSet<int>();
        var pageTargets = new List<(int Target, GumpElement Button)>();

        foreach (var e in Elements)
        {
            if (e.Name == "page")
            {
                pagesDeclared.Add(e.Page);
                continue;
            }

            if (IsVisual(e.Name))
            {
                pagesWithContent.Add(e.Page);
            }

            if (e == frame || !IsVisual(e.Name))
            {
                // Non-visual commands (nomove, group, tooltip) have no position.
            }
            else if (e.HasBox)
            {
                if (e.X < frame.X || e.Y < frame.Y || e.Right > frame.Right || e.Bottom > frame.Bottom)
                {
                    problems.Add($"outside frame {frame.Width}x{frame.Height}: {e}");
                }
            }
            else if (e.X < frame.X || e.Y < frame.Y || e.X > frame.Right - pointMargin || e.Y > frame.Bottom - pointMargin)
            {
                problems.Add($"outside frame {frame.Width}x{frame.Height}: {e}");
            }

            switch (e.Name)
            {
                // button x y up down type page id: type 1 replies with id, type 0 switches to page.
                case "button" when e.Args[4] == 1:
                    if (e.Args[6] != 0 && !replyButtons.TryAdd(e.Args[6], e))
                    {
                        problems.Add($"reply button id {e.Args[6]} used twice: {replyButtons[e.Args[6]]} and {e}");
                    }
                    break;
                case "button" when e.Args[4] == 0:
                    pageTargets.Add((e.Args[5], e));
                    break;
                case "textentry" or "textentrylimited":
                    if (!entryIds.TryAdd(e.Args[5], e))
                    {
                        problems.Add($"text entry id {e.Args[5]} used twice: {entryIds[e.Args[5]]} and {e}");
                    }
                    break;
            }
        }

        foreach (var (target, button) in pageTargets)
        {
            if (!pagesDeclared.Contains(target))
            {
                problems.Add($"page button to missing page {target}: {button}");
            }
        }

        foreach (var page in pagesDeclared)
        {
            if (page != 0 && !pagesWithContent.Contains(page))
            {
                problems.Add($"page {page} is empty");
            }
        }

        return problems;
    }

    private static bool IsVisual(string name) =>
        name is not ("page" or "nomove" or "noclose" or "nodispose" or "noresize" or "group" or "endgroup"
            or "tooltip" or "mastergump" or "itemproperty");

    public string Dump()
    {
        var text = new StringBuilder();
        text.AppendLine($"{TypeName}: {Elements.Count} elements, {Strings.Count} strings, {PacketLength} bytes");
        foreach (var e in Elements)
        {
            text.AppendLine(e.ToString());
        }

        return text.ToString();
    }
}
