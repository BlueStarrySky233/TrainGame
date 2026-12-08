using UnityEngine;
using UnityEditor;

/// <summary>
/// Shared inspector block for the FastSky cloud layer of a weather type.
///
/// The weather package uses hand written inspectors, so the ten cloud inputs of FastSky are
/// drawn here once instead of being copy pasted into all five weather inspectors. The order
/// matches the FastSky documentation: colour, brightness, anisotropy, density, height,
/// thickness, softness, speed, twirl, scale.
/// </summary>
public static class FastSky_CloudInspector
{
    private const int kFieldWidth = 60;
    private const int kSliderWidth = 150;

    public static void Draw(Weather_Base weather, Weather_Controller.WeatherType weatherType, bool showTips)
    {
        if (weather == null)
            return;

        EditorGUILayout.HelpBox("FastSky cloud layer (only used when the skybox material uses the FastSky shader)", MessageType.None, true);

        if (showTips == true)
        {
            EditorGUILayout.HelpBox(
                "FastSky draws the sky, the stars and the clouds inside one shader, so these ten values are the whole cloud layer for this weather type.\n\n" +
                "Cloud colour / brightness work in every weather. The shape values are what makes an overcast read as an overcast instead of a dimmed sunny sky:\n" +
                "Density and Thickness cover the sky, Height lifts the deck off the horizon, Softness rounds the edges, Anisotropy adds the bright silver rim (low values read as thick stratus), Speed is the apparent wind, Twirl stretches the sheets, Scale sets how big the individual cloud masses are.",
                MessageType.Info, true);
        }

        weather.GetSet_cCloudColor = ColourField("Cloud colour: ", weather.GetSet_cCloudColor);
        weather.GetSet_fCloudBrightness = FloatField("Cloud brightness: ", weather.GetSet_fCloudBrightness);
        weather.GetSet_fCloudAnisotropy = SliderField("Cloud anisotropy: ", weather.GetSet_fCloudAnisotropy, 0.0f, 1.0f);
        weather.GetSet_fCloudDensity = FloatField("Cloud density: ", weather.GetSet_fCloudDensity);
        weather.GetSet_fCloudHeight = SliderField("Cloud height: ", weather.GetSet_fCloudHeight, 0.0f, 1.0f);
        weather.GetSet_fCloudThickness = SliderField("Cloud thickness: ", weather.GetSet_fCloudThickness, 0.0f, 1.0f);
        weather.GetSet_fCloudSoftness = SliderField("Cloud softness: ", weather.GetSet_fCloudSoftness, 0.0f, 1.0f);
        weather.GetSet_fCloudSpeed = FloatField("Cloud speed: ", weather.GetSet_fCloudSpeed);
        weather.GetSet_fCloudTwirl = SliderField("Cloud twirl: ", weather.GetSet_fCloudTwirl, 0.0f, 5.0f);
        weather.GetSet_fCloudScale = FloatField("Cloud scale: ", weather.GetSet_fCloudScale);
        weather.GetSet_fStarBrightness = FloatField("Star brightness: ", weather.GetSet_fStarBrightness);

        if (GUILayout.Button("Apply suggested " + weatherType + " cloud preset"))
        {
            Undo.RecordObject(weather, "Apply FastSky cloud preset");
            FastSky_CloudPresets.Apply(weather, weatherType);
            EditorUtility.SetDirty(weather);
        }
    }

    private static Color ColourField(string label, Color value)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(label);
        value = EditorGUILayout.ColorField("", value, GUILayout.MaxWidth(kFieldWidth * 2));
        GUILayout.EndHorizontal();
        return value;
    }

    private static float FloatField(string label, float value)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(label);
        value = EditorGUILayout.FloatField("", value, GUILayout.MaxWidth(kFieldWidth));
        GUILayout.EndHorizontal();
        return value;
    }

    private static float SliderField(string label, float value, float min, float max)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(label);
        value = EditorGUILayout.Slider("", value, min, max, GUILayout.MaxWidth(kSliderWidth));
        GUILayout.EndHorizontal();
        return value;
    }
}
