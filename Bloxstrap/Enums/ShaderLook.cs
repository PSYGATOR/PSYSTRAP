namespace Bloxstrap.Enums
{
    // PSYstrap: stored as an int in Settings.json - only append new values.
    // Every look except None has a pixel shader with the same name in Resources\Shaders\Looks.hlsl.
    public enum ShaderLook
    {
        [EnumName(StaticName = "Off")]
        None,

        [EnumName(StaticName = "Hand drawn")]
        HandDrawn,

        [EnumName(StaticName = "Reflective")]
        Reflective,

        [EnumName(StaticName = "Neon")]
        Neon,

        [EnumName(StaticName = "Cinema")]
        Cinema,

        [EnumName(StaticName = "Comic book")]
        ComicBook,

        [EnumName(StaticName = "Dream")]
        Dream,

        [EnumName(StaticName = "Retro")]
        Retro,

        [EnumName(StaticName = "Old handheld")]
        OldHandheld,

        [EnumName(StaticName = "RTX")]
        Rtx
    }
}
