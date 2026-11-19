using System.Text.Json.Serialization;

namespace NodeAudioRepeater.Core.Serialization.Dtos;

[JsonConverter(typeof(JsonStringEnumConverter<NodeTypeDto>))]
public enum NodeTypeDto
{
    InputDevice = 0,
    OutputDevice = 1,
    Mixer = 2,
    Processing = 3
}

[JsonConverter(typeof(JsonStringEnumConverter<PortDirectionDto>))]
public enum PortDirectionDto
{
    Input = 0,
    Output = 1
}

[JsonConverter(typeof(JsonStringEnumConverter<QualityModeDto>))]
public enum QualityModeDto
{
    Manual = 0,
    AutoWorstSource = 1,
    AutoBestSource = 2
}

[JsonConverter(typeof(JsonStringEnumConverter<AudioEncodingDto>))]
public enum AudioEncodingDto
{
    Pcm = 1,
    IeeeFloat = 3,
    Extensible = 4
}

[JsonConverter(typeof(JsonStringEnumConverter<NodeBufferModeDto>))]
public enum NodeBufferModeDto
{
    Global = 0,
    Auto = 1,
    Manual = 2
}