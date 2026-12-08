using UnityEngine;

/// <summary>
/// Starting points for the FastSky cloud layer, one entry per weather type.
///
/// These are NOT applied automatically: the weather types keep the FastSky material defaults
/// (thin, bright, fair weather cloud) until you tune them or press the preset button in the
/// inspector. Each value is a direction, not a law, so adjust it against your own exposure:
///
///   Density + Thickness   - how much sky the layer covers. Rain and storm want both high.
///   Brightness            - how much light the cloud body returns. Overcast has to go down,
///                           otherwise the sky stays sunny looking while the ground is grey.
///   Anisotropy            - forward scattering. High gives the bright silver rim of fair
///                           weather cumulus, lower (0.75-0.85) reads as thick stratus.
///   Softness              - edge falloff. Overcast and snow are softer than fair weather.
///   Speed                 - apparent wind. Storms move fast, snow almost hangs.
///   Twirl                 - wispy / stretched streaks. Storm sheets get high twirl.
///   Scale                 - texture tiling. Lower value = fewer, bigger cloud masses.
///   Colour                - cloud body colour. Rain and storm go cold grey, snow stays white.
/// </summary>
public static class FastSky_CloudPresets
{
    /// <summary>One complete cloud setup for a weather type.</summary>
    public struct Entry
    {
        public Color colour;
        public float brightness;
        public float anisotropy;
        public float density;
        public float height;
        public float thickness;
        public float softness;
        public float speed;
        public float twirl;
        public float scale;
        public float starBrightness;
    }

    /// <summary>
    /// The suggested cloud setup for a weather type. RANDOM falls back to the cloudy setup.
    /// </summary>
    public static Entry Get(Weather_Controller.WeatherType weatherType)
    {
        switch (weatherType)
        {
            // Fair weather: exactly the RealisticSky material values, thin and bright.
            case Weather_Controller.WeatherType.SUN:
                return new Entry
                {
                    colour = new Color(0.931615f, 0.931615f, 0.931615f, 1.0f),
                    brightness = 60.0f,
                    anisotropy = 0.90f,
                    density = 2.0f,
                    height = 0.0f,
                    thickness = 0.10f,
                    softness = 0.50f,
                    speed = 5.0f,
                    twirl = 0.50f,
                    scale = 0.50f,
                    starBrightness = 500.0f
                };

            // Broken cloud: visible cover, sun still gets through, slower and slightly softer.
            case Weather_Controller.WeatherType.CLOUDY:
                return new Entry
                {
                    colour = new Color(0.72f, 0.72f, 0.72f, 1.0f),
                    brightness = 30.0f,
                    anisotropy = 0.90f,
                    density = 6.0f,
                    height = 0.05f,
                    thickness = 0.35f,
                    softness = 0.55f,
                    speed = 4.0f,
                    twirl = 0.60f,
                    scale = 0.50f,
                    starBrightness = 0.0f
                };

            // Rain: solid low deck, cold grey, fast moving, no sun disc to speak of.
            case Weather_Controller.WeatherType.RAIN:
                return new Entry
                {
                    colour = new Color(0.45f, 0.46f, 0.48f, 1.0f),
                    brightness = 12.0f,
                    anisotropy = 0.82f,
                    density = 11.0f,
                    height = 0.10f,
                    thickness = 0.60f,
                    softness = 0.60f,
                    speed = 8.0f,
                    twirl = 0.65f,
                    scale = 0.45f,
                    starBrightness = 0.0f
                };

            // Storm: heaviest and darkest deck, fast streaks, almost no forward scattering.
            case Weather_Controller.WeatherType.THUNDERSTORM:
                return new Entry
                {
                    colour = new Color(0.28f, 0.30f, 0.34f, 1.0f),
                    brightness = 5.0f,
                    anisotropy = 0.75f,
                    density = 15.0f,
                    height = 0.15f,
                    thickness = 0.78f,
                    softness = 0.62f,
                    speed = 13.0f,
                    twirl = 0.90f,
                    scale = 0.40f,
                    starBrightness = 0.0f
                };

            // Snow: thick but bright (snow cloud reflects a lot), soft edges, almost no drift,
            // finer texture tiling so the layer reads as an even overcast rather than as blobs.
            case Weather_Controller.WeatherType.SNOW:
                return new Entry
                {
                    colour = new Color(0.95f, 0.95f, 0.96f, 1.0f),
                    brightness = 34.0f,
                    anisotropy = 0.92f,
                    density = 8.0f,
                    height = 0.05f,
                    thickness = 0.55f,
                    softness = 0.70f,
                    speed = 2.0f,
                    twirl = 0.35f,
                    scale = 0.65f,
                    starBrightness = 60.0f
                };

            default:
                return Get(Weather_Controller.WeatherType.CLOUDY);
        }
    }

    /// <summary>
    /// Copies the suggested values onto a weather type. Call it from the inspector or from
    /// your own setup code; nothing calls it automatically.
    /// </summary>
    public static void Apply(Weather_Base weather, Weather_Controller.WeatherType weatherType)
    {
        if (weather == null)
            return;

        Entry entry = Get(weatherType);

        weather.GetSet_cCloudColor = entry.colour;
        weather.GetSet_fCloudBrightness = entry.brightness;
        weather.GetSet_fCloudAnisotropy = entry.anisotropy;
        weather.GetSet_fCloudDensity = entry.density;
        weather.GetSet_fCloudHeight = entry.height;
        weather.GetSet_fCloudThickness = entry.thickness;
        weather.GetSet_fCloudSoftness = entry.softness;
        weather.GetSet_fCloudSpeed = entry.speed;
        weather.GetSet_fCloudTwirl = entry.twirl;
        weather.GetSet_fCloudScale = entry.scale;
        weather.GetSet_fStarBrightness = entry.starBrightness;
    }
}
