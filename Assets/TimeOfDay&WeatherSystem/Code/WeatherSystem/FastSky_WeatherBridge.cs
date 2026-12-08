using UnityEngine;

/// <summary>
/// Bridge between the Time of Day &amp; Weather system and FastSky sky materials.
///
/// FastSky keeps the sky, the sun disc, the stars and the clouds inside a single
/// Shader Graph ("GapperGames/FastSky"), so the properties this package used before
/// ("_Tint" for the legacy six sided skybox, "_SkyTint"/"_GroundColor" for the
/// procedural skybox and a separate cloud material) do not exist on it. Writing those
/// names silently does nothing, which is why the weather used to have no effect on
/// the FastSky skybox.
///
/// This helper translates the weather colours into the properties FastSky really
/// exposes (reference names come from FastSky/Shaders/FastSky.shadergraph) and fades
/// them with the same "lerp towards target" pattern the rest of the package uses.
/// </summary>
public static class FastSky_WeatherBridge
{
    /// <summary>Tolerance used to avoid touching the material every single frame.</summary>
    private const float kColourEpsilon = 0.0005f;
    private const float kFloatEpsilon = 0.0005f;

    // FastSky properties (display name -> generated reference name).
    private static readonly int _idDayColour = Shader.PropertyToID("_DayColour");
    private static readonly int _idEveningColour = Shader.PropertyToID("_EveningColour");
    private static readonly int _idCloudColour = Shader.PropertyToID("_CloudColour");
    private static readonly int _idCloudBrightness = Shader.PropertyToID("_CloudBrightness");
    private static readonly int _idCloudAnisotropy = Shader.PropertyToID("_CloudAnisotropy");
    private static readonly int _idCloudDensity = Shader.PropertyToID("_CloudDensity");
    private static readonly int _idCloudHeight = Shader.PropertyToID("_CloudHeight");
    private static readonly int _idCloudThickness = Shader.PropertyToID("_CloudThickness");
    private static readonly int _idCloudSoftness = Shader.PropertyToID("_CloudSoftness");
    private static readonly int _idCloudSpeed = Shader.PropertyToID("_CloudSpeed");
    private static readonly int _idCloudTwirl = Shader.PropertyToID("_CloudTwirl");
    private static readonly int _idCloudScale = Shader.PropertyToID("_CloudScale");
    private static readonly int _idStarBrightness = Shader.PropertyToID("_StarBrightness");

    /// <summary>
    /// One weather type's cloud layer. Mirrors the ten FastSky cloud inputs.
    /// </summary>
    public struct CloudSettings
    {
        /// <summary>Colour of the cloud layer.</summary>
        public Color colour;

        /// <summary>How bright the clouds are lit.</summary>
        public float brightness;

        /// <summary>How much light is scattered through the clouds (0-1, ~1 gives silver edges).</summary>
        public float anisotropy;

        /// <summary>How dense the clouds are.</summary>
        public float density;

        /// <summary>How high up the clouds stop (0-1).</summary>
        public float height;

        /// <summary>How much of the sky the clouds cover (0-1).</summary>
        public float thickness;

        /// <summary>How soft the cloud edges are (0-1).</summary>
        public float softness;

        /// <summary>How fast the cloud layer moves.</summary>
        public float speed;

        /// <summary>How wispy / stretched the clouds are (0-5).</summary>
        public float twirl;

        /// <summary>Tiling of the cloud texture (lower = bigger cloud shapes).</summary>
        public float scale;
    }

    /// <summary>
    /// Returns true when the material is a FastSky sky material.
    /// Property probing is the reliable test; the shader name is only a fallback so
    /// renamed materials of the same graph are still recognised.
    /// </summary>
    public static bool IsFastSky(Material material)
    {
        if (material == null)
            return false;

        if (material.HasProperty(_idDayColour) &&
            material.HasProperty(_idCloudThickness) &&
            material.HasProperty(_idCloudBrightness) &&
            material.HasProperty(_idStarBrightness))
            return true;

        Shader shader = material.shader;
        if (shader == null)
            return false;

        string shaderName = shader.name;
        return !string.IsNullOrEmpty(shaderName) &&
               shaderName.IndexOf("FastSky", System.StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary>
    /// Picks the material the weather should drive: the one assigned on the controller
    /// first, then whatever is currently used as RenderSettings skybox. Returns null when
    /// neither is a FastSky material.
    /// </summary>
    public static Material Resolve(Material preferred)
    {
        if (IsFastSky(preferred))
            return preferred;

        Material active = RenderSettings.skybox;
        return IsFastSky(active) ? active : null;
    }

    /// <summary>
    /// Sky tint of the current timeset. FastSky splits the sky into a day colour and an
    /// evening colour, so the old "sky tint" drives _DayColour and the old "ground /
    /// horizon colour" drives _EveningColour.
    /// </summary>
    public static void ApplySky(Material material, Color dayColour, Color eveningColour, float blend)
    {
        if (material == null)
            return;

        LerpColour(material, _idDayColour, dayColour, blend);
        LerpColour(material, _idEveningColour, eveningColour, blend);
    }

    /// <summary>
    /// Cloud colour plus the nine FastSky cloud shape / motion knobs the weather types vary.
    /// Values are clamped to the ranges the shader graph declares so a slider can not push the
    /// cloud layer into a degenerate state (infinite tiling, negative density, ...).
    /// </summary>
    public static void ApplyClouds(Material material, CloudSettings clouds, float blend)
    {
        if (material == null)
            return;

        LerpColour(material, _idCloudColour, clouds.colour, blend);

        LerpFloat(material, _idCloudBrightness, Mathf.Max(0.0f, clouds.brightness), blend);
        LerpFloat(material, _idCloudAnisotropy, Mathf.Clamp01(clouds.anisotropy), blend);
        LerpFloat(material, _idCloudDensity, Mathf.Max(0.0f, clouds.density), blend);
        LerpFloat(material, _idCloudHeight, Mathf.Clamp01(clouds.height), blend);
        LerpFloat(material, _idCloudThickness, Mathf.Clamp01(clouds.thickness), blend);
        LerpFloat(material, _idCloudSoftness, Mathf.Clamp01(clouds.softness), blend);
        LerpFloat(material, _idCloudSpeed, Mathf.Max(0.0f, clouds.speed), blend);

        // Twirl is a 0-5 slider in the graph, scale is a free float used as tiling.
        LerpFloat(material, _idCloudTwirl, Mathf.Clamp(clouds.twirl, 0.0f, 5.0f), blend);
        LerpFloat(material, _idCloudScale, Mathf.Max(0.01f, clouds.scale), blend);
    }

    /// <summary>
    /// Star brightness so overcast weather can hide the night sky.
    /// </summary>
    public static void ApplyStars(Material material, float starBrightness, float blend)
    {
        if (material == null)
            return;

        LerpFloat(material, _idStarBrightness, Mathf.Max(0.0f, starBrightness), blend);
    }

    private static void LerpColour(Material material, int propertyID, Color target, float blend)
    {
        if (!material.HasProperty(propertyID))
            return;

        float t = Mathf.Clamp01(blend);
        if (t >= 1.0f)
        {
            Color current = material.GetColor(propertyID);
            if (Mathf.Abs(current.r - target.r) < kColourEpsilon &&
                Mathf.Abs(current.g - target.g) < kColourEpsilon &&
                Mathf.Abs(current.b - target.b) < kColourEpsilon &&
                Mathf.Abs(current.a - target.a) < kColourEpsilon)
                return;

            material.SetColor(propertyID, target);
            return;
        }

        material.SetColor(propertyID, Color.Lerp(material.GetColor(propertyID), target, t));
    }

    private static void LerpFloat(Material material, int propertyID, float target, float blend)
    {
        if (!material.HasProperty(propertyID))
            return;

        float current = material.GetFloat(propertyID);
        if (Mathf.Abs(current - target) < kFloatEpsilon)
            return;

        float t = Mathf.Clamp01(blend);
        material.SetFloat(propertyID, t >= 1.0f ? target : Mathf.Lerp(current, target, t));
    }
}
