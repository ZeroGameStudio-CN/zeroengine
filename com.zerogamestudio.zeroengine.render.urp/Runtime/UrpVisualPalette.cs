namespace ZeroEngine.Render.Urp
{
    /// <summary>Packaged palette variants for Unity's standard Sprite and URP shaders.</summary>
    public static class UrpVisualPalette
    {
        public static string AdapterName(string sourceShader) => sourceShader switch
        {
            "Sprites/Default" => "Hidden/ZeroEngine/Palette/Sprite",
            "Universal Render Pipeline/2D/Sprite-Lit-Default" => "Hidden/ZeroEngine/Palette/SpriteLit",
            "Universal Render Pipeline/2D/Sprite-Unlit-Default" => "Hidden/ZeroEngine/Palette/SpriteUnlit",
            "Universal Render Pipeline/Particles/Unlit" => "Hidden/ZeroEngine/Palette/ParticlesUnlit",
            "Universal Render Pipeline/Particles/Lit" => "Hidden/ZeroEngine/Palette/ParticlesLit",
            "Universal Render Pipeline/Lit" => "Hidden/ZeroEngine/Palette/Lit",
            _ => null
        };
    }
}
