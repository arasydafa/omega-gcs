using Gcs.Core.Parsing;
using Gcs.Core.Profile;

namespace Gcs.Tests;

public sealed class FrameChecksumTests
{
    [Fact]
    public void A_Checksum_Survives_Profile_Json()
    {
        var loader = new ProfileLoader();
        MissionProfile profile = LegacyMissionProfile.Create() with
        {
            Wire = LegacyMissionProfile.Create().Wire with
            {
                RequireFieldCount = 34,
                Checksum = new ChecksumProfile
                {
                    Kind = "crc32",
                    FieldIndex = 33,
                    Scope = FrameChecksum.ScopeFields,
                    Format = FrameChecksum.FormatHex,
                },
            },
        };

        MissionProfile? reloaded = loader.FromJson(loader.ToJson(profile));

        Assert.NotNull(reloaded);
        Assert.Null(loader.LastError);
        ChecksumProfile? checksum = reloaded!.ToParserOptions().Checksum;
        Assert.NotNull(checksum);
        Assert.Equal("crc32", checksum!.Kind);
        Assert.Equal(33, checksum.FieldIndex);
        Assert.Empty(reloaded.Validate());
    }

    [Fact]
    public void Known_Crc_Vectors_Match()
    {
        Assert.Equal(0x29B1u, FrameChecksum.Compute("crc16-ccitt", "123456789"));
        Assert.Equal(0xCBF43926u, FrameChecksum.Compute("crc32", "123456789"));
    }

    [Fact]
    public void A_Valid_Xor8_Frame_Parses()
    {
        TelemetryParser parser = Parser(XorProfile(), out _, out _);
        string frame = Frame("2722", "C", "xor8");

        ParseResult result = parser.Parse(frame);

        Assert.True(result.Success, result.Message);
        Assert.Equal("C", result.Packet!.Container.PacketType);
    }

    [Fact]
    public void A_Corrupted_Checksum_Rejects_The_Frame()
    {
        TelemetryParser parser = Parser(XorProfile(), out _, out _);
        string frame = Frame("2722", "C", "xor8");
        string[] parts = frame.Trim('#', '~').Split(',');
        parts[2] = "FF";
        string corrupted = "#" + string.Join(',', parts) + "~";

        ParseResult result = parser.Parse(corrupted);

        Assert.False(result.Success);
        Assert.Equal(ParseError.ChecksumMismatch, result.Error);
    }

    [Fact]
    public void Prefix_Scope_Hashes_Only_The_Fields_Before_The_Checksum()
    {
        var spec = new ChecksumProfile
        {
            Kind = "sum8",
            FieldIndex = 2,
            Scope = FrameChecksum.ScopePrefix,
            Format = FrameChecksum.FormatDecimal,
        };

        string payload = "2722,C";
        string frame = $"#2722,C,{FrameChecksum.Compute("sum8", payload)}~";
        TelemetryParser parser = Parser(spec, out _, out _);

        Assert.True(parser.Parse(frame).Success);

        string wrong = $"#2722,D,{FrameChecksum.Compute("sum8", payload)}~";
        Assert.Equal(ParseError.ChecksumMismatch, parser.Parse(wrong).Error);
    }

    [Fact]
    public void An_Unknown_Checksum_Profile_Is_Rejected_By_Validation()
    {
        var spec = new ChecksumProfile { Kind = "md5", FieldIndex = 2 };

        Assert.NotNull(FrameChecksum.ValidateSpec(spec));
        Assert.Null(FrameChecksum.ValidateSpec(null));
        Assert.Null(FrameChecksum.ValidateSpec(new ChecksumProfile { Kind = "xor8", FieldIndex = 2 }));
    }

    private static TelemetryParser Parser(out ParserOptions options, out TelemetrySchema schema)
        => Parser(null, out options, out schema);

    private static ChecksumProfile XorProfile()
        => new()
        {
            Kind = "xor8",
            FieldIndex = 2,
            Scope = FrameChecksum.ScopeFields,
            Format = FrameChecksum.FormatHex,
        };

    private static TelemetryParser Parser(
        ChecksumProfile? checksum,
        out ParserOptions options,
        out TelemetrySchema schema)
    {
        options = new ParserOptions
        {
            Header = "#",
            Footer = "~",
            Delimiter = FieldDelimiter.Comma,
            RequireFieldCount = 3,
            Checksum = checksum,
        };

        schema = new TelemetrySchema
        {
            Container =
            [
                new SchemaField { Name = "teamId", Index = 0 },
                new SchemaField { Name = "packetType", Index = 1 },
            ],
            Payloads = Array.Empty<PayloadSchema>(),
        };

        return new TelemetryParser(options, schema);
    }

    private static string Frame(string team, string packetType, string kind)
    {
        string payload = $"{team},{packetType}";
        string checksum = FrameChecksum.Compute(kind, payload).ToString("X2");
        return $"#{payload},{checksum}~";
    }
}
