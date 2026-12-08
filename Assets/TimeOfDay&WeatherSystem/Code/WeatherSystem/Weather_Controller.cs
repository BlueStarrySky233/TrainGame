using UnityEngine;
using System.Collections;

public class Weather_Controller : MonoBehaviour 
{
    /********** ----- VARIABLES ----- **********/

    // We only have a GET for this as this is only used for debugging
    private bool _bChangeWeather;

    // Int with the new weather if we get a new type
    private int _iNewWeather;
    private bool _bStartWeatherChange;
    private float _fTimeChangeWeatherStart;
    private float _fTimeChangeWeatherEnd;

    /// <summary>
    /// Which skybox flavour the weather system should drive.
    /// AUTO inspects the assigned / active skybox material, so an existing scene keeps
    /// working after the FastSky package is dropped in.
    /// </summary>
    public enum SkyboxMode
    {
        AUTO,
        LEGACY_TINT,
        PROCEDURAL,
        FASTSKY,
        NUMBEROFSKYBOXTYPES
    };

    [SerializeField]
    private SkyboxMode _enSkyboxMode = SkyboxMode.AUTO;

    // Procedural skybox
    [SerializeField]
    private bool _bUsingProceduralSkybox;

    /********** FASTSKY Settings **********/

    /// <summary>
    /// FastSky ships FastSky_Sun_Color, which writes the sun light intensity / colour and
    /// the ambient intensity every frame. That fights the weather fades, so the controller
    /// turns it off and becomes the single owner of the sun while FastSky mode is active.
    /// </summary>
    [SerializeField]
    private bool _bFastSkyTakeOverSun = true;

    /// <summary>
    /// Multiplier applied to the sun light intensity in FastSky mode. FastSky's demo runs
    /// the directional light around 5 when the weather intensity is 1, so a value around
    /// 5 keeps the scene readable after the controller takes over the light.
    /// </summary>
    [SerializeField]
    private float _fFastSkySunIntensityScale = 5.0f;

    /// <summary>
    /// FastSky_Sun_Color also drove RenderSettings.ambientIntensity (bright by day, dimmer
    /// at night). Keep that behaviour alive while the controller owns the sun.
    /// </summary>
    [SerializeField]
    private bool _bFastSkyDriveAmbient = true;

    [SerializeField]
    private float _fFastSkyAmbientDay = 1.0f;

    [SerializeField]
    private float _fFastSkyAmbientNight = 2.5f;

    // Legacy / procedural skybox properties, kept so old scenes keep working
    private static readonly int _idLegacySkyTint = Shader.PropertyToID("_Tint");
    private static readonly int _idProceduralSkyTint = Shader.PropertyToID("_SkyTint");
    private static readonly int _idProceduralGround = Shader.PropertyToID("_GroundColor");

    // Runtime state for the skybox adapter
    private Material _matFastSkyActive;
    private SkyboxMode _enResolvedSkyboxMode = SkyboxMode.AUTO;
    private bool _bSkyboxModeResolved;
    private bool _bWarnedMissingFastSky;
    private bool _bLoggedFastSkyFallback;

    private readonly Weather_Base[] _cWeatherByType = new Weather_Base[(int)WeatherType.NUMBEROFWEATHERTYPES];

    // Weather change
    [SerializeField]
    private bool _bUseSun = true;

    [SerializeField]
    private bool _bUseCloudy = true;

    [SerializeField]
    private bool _bUseRain = true;

    [SerializeField]
    private bool _bUseThunderstorm = true;

    [SerializeField]
    private bool _bUseSnow = true;

    [SerializeField]
    private bool _bUseRandomWeather = true;

    [SerializeField]
    private bool _bUseRandomDaysWeather;

    private int _iAmountOfDaysToNewWeather;

    // * Does not need SerializeField as this won't change from editor
    private int _iAmountOfDaysSinceLastWeather;

    [SerializeField]
    private int _iChangeWeatherAfterDays = 4;

    [SerializeField]
    private int _iMinAmountOfDaysToNewWeather = 1;

    [SerializeField]
    private int _iMaxAmountOfDaysToNewWeather = 10;

    private float _fCurrTemp;

    public GameObject gTimeOfDay;
    public Material matClouds;
    public Material matSkybox;

    public enum WeatherType
    {
        RANDOM,
        SUN,
        CLOUDY,
        RAIN,
        THUNDERSTORM,
        SNOW,
        NUMBEROFWEATHERTYPES
    };

    public WeatherType en_CurrWeather;

    [HideInInspector]
    public WeatherType en_LastWeather;

    /********** ----- GETTERS AND SETTERS ----- **********/

    public bool Get_bChangeWeather { get { return _bChangeWeather; } }
    public bool Get_bStartWeatherChange { get { return _bStartWeatherChange; } }
    public float Get_fTimeChangeWeatherStart { get { return _fTimeChangeWeatherStart; } }
    public int Get_iAmountOfDaysToNewWeather { get { return _iAmountOfDaysToNewWeather; } }

    public bool GetSet_bUsingProceduralSkybox
    {
        get { return _bUsingProceduralSkybox; }
        set { _bUsingProceduralSkybox = value; }
    }

    public SkyboxMode GetSet_enSkyboxMode
    {
        get { return _enSkyboxMode; }
        set
        {
            if (_enSkyboxMode != value)
            {
                _enSkyboxMode = value;
                _bSkyboxModeResolved = false;
                _bWarnedMissingFastSky = false;
                _bLoggedFastSkyFallback = false;
            }
        }
    }

    /// <summary>Skybox mode that is actually in use (AUTO resolved to a concrete mode).</summary>
    public SkyboxMode Get_enResolvedSkyboxMode
    {
        get
        {
            if (!_bSkyboxModeResolved)
                ResolveSkyboxMode();

            return _enResolvedSkyboxMode;
        }
    }

    public bool GetSet_bFastSkyTakeOverSun
    {
        get { return _bFastSkyTakeOverSun; }
        set { _bFastSkyTakeOverSun = value; }
    }

    public float GetSet_fFastSkySunIntensityScale
    {
        get { return _fFastSkySunIntensityScale; }
        set { _fFastSkySunIntensityScale = value; }
    }

    public bool GetSet_bFastSkyDriveAmbient
    {
        get { return _bFastSkyDriveAmbient; }
        set { _bFastSkyDriveAmbient = value; }
    }

    public float GetSet_fFastSkyAmbientDay
    {
        get { return _fFastSkyAmbientDay; }
        set { _fFastSkyAmbientDay = value; }
    }

    public float GetSet_fFastSkyAmbientNight
    {
        get { return _fFastSkyAmbientNight; }
        set { _fFastSkyAmbientNight = value; }
    }

    /// <summary>
    /// Re-detects the skybox material. Call it if the skybox material is swapped at runtime.
    /// </summary>
    public void RefreshSkyboxMode()
    {
        _bSkyboxModeResolved = false;
        _bWarnedMissingFastSky = false;
        _bLoggedFastSkyFallback = false;
        ResolveSkyboxMode();

        if (_enResolvedSkyboxMode == SkyboxMode.FASTSKY)
            TakeOverSunFromFastSky();
    }

    public bool GetSet_bUseSun
    {
        get { return _bUseSun; }
        set { _bUseSun = value; }
    }

    public bool GetSet_bUseCloudy
    {
        get { return _bUseCloudy; }
        set { _bUseCloudy = value; }
    }

    public bool GetSet_bUseRain
    {
        get { return _bUseRain; }
        set { _bUseRain = value; }
    }

    public bool GetSet_bUseThunderstorm
    {
        get { return _bUseThunderstorm; }
        set { _bUseThunderstorm = value; }
    }

    public bool GetSet_bUseSnow
    {
        get { return _bUseSnow; }
        set { _bUseSnow = value; }
    }

    public bool GetSet_bUseRandomWeather
    {
        get { return _bUseRandomWeather; }
        set { _bUseRandomWeather = value; }
    }

    public bool GetSet_bUseRandomDaysWeather
    {
        get { return _bUseRandomDaysWeather; }
        set { _bUseRandomDaysWeather = value; }
    }

    public int GetSet_iChangeWeatherAfterDays
    {
        get { return _iChangeWeatherAfterDays; }
        set { _iChangeWeatherAfterDays = value; }
    }

    public int GetSet_iAmountOfDaysSinceLastWeather
    {
        get { return _iAmountOfDaysSinceLastWeather; }
        set { _iAmountOfDaysSinceLastWeather = value; }
    }

    public int GetSet_iMinAmountOfDaysToNewWeather
    {
        get { return _iMinAmountOfDaysToNewWeather; }
        set { _iMinAmountOfDaysToNewWeather = value; }
    }

    public int GetSet_iMaxAmountOfDaysToNewWeather
    {
        get { return _iMaxAmountOfDaysToNewWeather; }
        set { _iMaxAmountOfDaysToNewWeather = value; }
    }

    public float GetSet_fCurrTemp
    {
        get { return _fCurrTemp; }
        set { _fCurrTemp = value; }
    }

	void Start () 
    {
        _fTimeChangeWeatherStart = 0.0f;
        _fTimeChangeWeatherEnd = 5.0f;

        ResolveSkyboxMode();

        if (_enResolvedSkyboxMode == SkyboxMode.FASTSKY)
            TakeOverSunFromFastSky();

        if (_bUseRandomDaysWeather == true)
            _iAmountOfDaysToNewWeather = Random.Range(_iMinAmountOfDaysToNewWeather, _iMaxAmountOfDaysToNewWeather);
        else
            _iAmountOfDaysToNewWeather = _iChangeWeatherAfterDays;

        if (en_CurrWeather == WeatherType.RANDOM && _bUseRandomWeather == true || en_CurrWeather == WeatherType.NUMBEROFWEATHERTYPES && _bUseRandomWeather == true)
            PickRandomWeather();
        else if (en_CurrWeather == WeatherType.RANDOM && _bUseRandomWeather == false || en_CurrWeather == WeatherType.NUMBEROFWEATHERTYPES && _bUseRandomWeather == false)
        {
            Debug.LogWarning("You haven't picked which weather to use, we default to SUN if the weather type is still set to \"RANDOM or NUMBEROFWEATHERTYPES\" and \"Use random weather\" is off");
            ExitCurrentWeather((int)WeatherType.SUN);
        }
        else
            EnterNewWeather((int)en_CurrWeather);
	}

	void Update () 
    {
        if (_bUseRandomWeather == true)
        {
            if (_bUseRandomDaysWeather == true)
            {
                if (_iAmountOfDaysSinceLastWeather >= _iAmountOfDaysToNewWeather)
                {
                    _bChangeWeather = true;
                    _iAmountOfDaysSinceLastWeather = 0;

                    _iAmountOfDaysToNewWeather = Random.Range(_iMinAmountOfDaysToNewWeather, _iMaxAmountOfDaysToNewWeather);
                }
            }
            else
            {
                if (_iAmountOfDaysSinceLastWeather >= _iChangeWeatherAfterDays)
                {
                    _bChangeWeather = true;
                    _iAmountOfDaysSinceLastWeather = 0;
                }
            }
        }

        if (_bChangeWeather == true)
            PickRandomWeather();

        if (_bStartWeatherChange == true)
            ExitCurrentWeather(_iNewWeather);
	}

    private void PickRandomWeather()
    {
        int Weather;
        Weather = Random.Range(1, (int)WeatherType.NUMBEROFWEATHERTYPES);

        if (Weather != (int)en_CurrWeather)
            CheckIfWeatherTypeIsOn(Weather);
        else
            Debug.Log("We got the same weather no change will happen!");

        // Set change weather bool so we don't try to change more then once!
        _bChangeWeather = false;
    }

    void CheckIfWeatherTypeIsOn(int NewWeatherType)
    {
        if (NewWeatherType == (int)WeatherType.SUN && _bUseSun != false)
        {
            _iNewWeather = NewWeatherType;
            _bStartWeatherChange = true;
        }
        else if (NewWeatherType == (int)WeatherType.CLOUDY && _bUseCloudy != false)
        {
            _iNewWeather = NewWeatherType;
            _bStartWeatherChange = true;
        }
        else if (NewWeatherType == (int)WeatherType.RAIN && _bUseRain != false)
        {
            _iNewWeather = NewWeatherType;
            _bStartWeatherChange = true;
        }
        else if (NewWeatherType == (int)WeatherType.THUNDERSTORM && _bUseThunderstorm != false)
        {
            _iNewWeather = NewWeatherType;
            _bStartWeatherChange = true;
        }
        else if (NewWeatherType == (int)WeatherType.SNOW && _bUseSnow != false)
        {
            _iNewWeather = NewWeatherType;
            _bStartWeatherChange = true;
        }
        else
        {
            Debug.Log("Weather type was not on, so we are trying again!");
            PickRandomWeather();
        }
    }

    void ChangeWeatherToSun()
    {
        en_CurrWeather = WeatherType.SUN;
        this.GetComponent<Weather_Sun>().enabled = true;
        this.GetComponent<Weather_Sun>().GetSet_bUseInit = true;
    }

    void ChangeWeatherToCloudy()
    {
        en_CurrWeather = WeatherType.CLOUDY;
        this.GetComponent<Weather_Cloudy>().enabled = true;
        this.GetComponent<Weather_Cloudy>().GetSet_bUseInit = true;
    }

    void ChangeWeatherToRain()
    {
        en_CurrWeather = WeatherType.RAIN;
        this.GetComponent<Weather_Rain>().enabled = true;
        this.GetComponent<Weather_Rain>().GetSet_bUseInit = true;
    }

    void ChangeWeatherToThunderstorm()
    {
        en_CurrWeather = WeatherType.THUNDERSTORM;
        this.GetComponent<Weather_Thunderstorm>().enabled = true;
        this.GetComponent<Weather_Thunderstorm>().GetSet_bUseInit = true;
    }

    void ChangeWeatherToSnow()
    {
        en_CurrWeather = WeatherType.SNOW;
        this.GetComponent<Weather_Snow>().enabled = true;
        this.GetComponent<Weather_Snow>().GetSet_bUseInit = true;
    }

    void ExitCurrentWeather(int NewWeatherType)
    {
        if (en_CurrWeather == WeatherType.RANDOM)
        {
            // Set our last weather type
            en_LastWeather = WeatherType.RANDOM;

            // Enter new weather type
            EnterNewWeather(NewWeatherType);

            // Reset values for changing weather
            _fTimeChangeWeatherStart = 0.0f;
            _bStartWeatherChange = false;
        }
        else if (en_CurrWeather == WeatherType.SUN)
        {
            en_LastWeather = WeatherType.SUN;
            _fTimeChangeWeatherStart += Time.deltaTime;

            // Call the exit function in the weather type
            this.GetComponent<Weather_Sun>().ExitWeatherEffect(this.GetComponent<Weather_Sun>().GetSet_gSoundEffect);

            // After we reached or set time, we start to change into the new weather type
            if (_fTimeChangeWeatherStart >= _fTimeChangeWeatherEnd)
            {
                this.GetComponent<Weather_Sun>().enabled = false;
                EnterNewWeather(NewWeatherType);

                _fTimeChangeWeatherStart = 0.0f;
                _bStartWeatherChange = false;
            }
        }
        else if (en_CurrWeather == WeatherType.CLOUDY)
        {
            en_LastWeather = WeatherType.CLOUDY;
            _fTimeChangeWeatherStart += Time.deltaTime;

            // Call the exit function in the weather type
            this.GetComponent<Weather_Cloudy>().ExitWeatherEffect(this.GetComponent<Weather_Cloudy>().GetSet_gSoundEffect);

            // After we reached or set time, we start to change into the new weather type
            if (_fTimeChangeWeatherStart >= _fTimeChangeWeatherEnd)
            {
                this.GetComponent<Weather_Cloudy>().enabled = false;
                EnterNewWeather(NewWeatherType);

                _fTimeChangeWeatherStart = 0.0f;
                _bStartWeatherChange = false;
            }
        }
        else if (en_CurrWeather == WeatherType.RAIN)
        {
            en_LastWeather = WeatherType.RAIN;
            _fTimeChangeWeatherStart += Time.deltaTime;

            // Call the exit function in the weather type
            this.GetComponent<Weather_Rain>().ExitWeatherEffect(this.GetComponent<Weather_Rain>().GetSet_gPartRain);

            // After we reached or set time, we start to change into the new weather type

            if (_fTimeChangeWeatherStart >= _fTimeChangeWeatherEnd)
            {
                this.GetComponent<Weather_Rain>().enabled = false;
                EnterNewWeather(NewWeatherType);

                _fTimeChangeWeatherStart = 0.0f;
                _bStartWeatherChange = false;
            }
        }
        else if (en_CurrWeather == WeatherType.THUNDERSTORM)
        {
            en_LastWeather = WeatherType.THUNDERSTORM;
            _fTimeChangeWeatherStart += Time.deltaTime;

            // Call the exit function in the weather type
            this.GetComponent<Weather_Thunderstorm>().ExitWeatherEffect(this.GetComponent<Weather_Thunderstorm>().GetSet_gPartRain);

            // After we reached or set time, we start to change into the new weather type
            if (_fTimeChangeWeatherStart >= _fTimeChangeWeatherEnd)
            {
                this.GetComponent<Weather_Thunderstorm>().enabled = false;
                EnterNewWeather(NewWeatherType);

                _fTimeChangeWeatherStart = 0.0f;
                _bStartWeatherChange = false;
            }
        }
        else if (en_CurrWeather == WeatherType.SNOW)
        {
            en_LastWeather = WeatherType.SNOW;
            _fTimeChangeWeatherStart += Time.deltaTime;

            // Call the exit function in the weather type
            this.GetComponent<Weather_Snow>().ExitWeatherEffect(this.GetComponent<Weather_Snow>().GetSet_gPartSnow);

            // After we reached or set time, we start to change into the new weather type
            if (_fTimeChangeWeatherStart >= _fTimeChangeWeatherEnd)
            {
                this.GetComponent<Weather_Snow>().enabled = false;
                EnterNewWeather(NewWeatherType);

                _fTimeChangeWeatherStart = 0.0f;
                _bStartWeatherChange = false;
            }
        }
    }

    private void EnterNewWeather(int NewWeather)
    {
        if (NewWeather == (int)WeatherType.SUN)
            ChangeWeatherToSun();
        else if (NewWeather == (int)WeatherType.CLOUDY)
            ChangeWeatherToCloudy();
        else if (NewWeather == (int)WeatherType.RAIN)
            ChangeWeatherToRain();
        else if (NewWeather == (int)WeatherType.THUNDERSTORM)
            ChangeWeatherToThunderstorm();
        else if (NewWeather == (int)WeatherType.SNOW)
            ChangeWeatherToSnow();
    }

    /// <summary>
    /// Works out which skybox flavour is in use and caches the FastSky material.
    /// AUTO resolves to FASTSKY as soon as a FastSky material is found, so an existing
    /// scene that already renders FastSky needs no extra setup.
    /// </summary>
    private void ResolveSkyboxMode()
    {
        if (_enSkyboxMode == SkyboxMode.AUTO)
        {
            _matFastSkyActive = FastSky_WeatherBridge.Resolve(matSkybox);

            if (_matFastSkyActive != null)
                _enResolvedSkyboxMode = SkyboxMode.FASTSKY;
            else
                _enResolvedSkyboxMode = _bUsingProceduralSkybox == true ? SkyboxMode.PROCEDURAL : SkyboxMode.LEGACY_TINT;
        }
        else if (_enSkyboxMode == SkyboxMode.FASTSKY)
        {
            _matFastSkyActive = FastSky_WeatherBridge.Resolve(matSkybox);
            _enResolvedSkyboxMode = SkyboxMode.FASTSKY;
        }
        else
        {
            _matFastSkyActive = null;
            _enResolvedSkyboxMode = _enSkyboxMode;
        }

        _bSkyboxModeResolved = true;

        if (_enResolvedSkyboxMode == SkyboxMode.FASTSKY &&
            _bLoggedFastSkyFallback == false &&
            _matFastSkyActive != null &&
            FastSky_WeatherBridge.IsFastSky(matSkybox) == false)
        {
            _bLoggedFastSkyFallback = true;
            Debug.Log("Weather_Controller: the assigned skybox material is not FastSky, driving the active RenderSettings skybox \"" +
                      _matFastSkyActive.name + "\" instead. Assign FastSky/Materials/RealisticSky.mat to the Skybox slot to remove this message.");
        }
    }

    /// <summary>
    /// Disables FastSky_Sun_Color so the weather system is the only script writing the sun
    /// light and the ambient intensity. Reflection is used on purpose so this package keeps
    /// compiling even if FastSky is removed from the project later.
    /// </summary>
    private void TakeOverSunFromFastSky()
    {
        if (_bFastSkyTakeOverSun == false || gTimeOfDay == null)
            return;

        ToD_Base timeOfDay = gTimeOfDay.GetComponent<ToD_Base>();
        if (timeOfDay == null || timeOfDay.lSun == null)
            return;

        MonoBehaviour fastSkyDriver = timeOfDay.lSun.GetComponent("FastSky_Sun_Color") as MonoBehaviour;
        if (fastSkyDriver != null && fastSkyDriver.enabled == true)
        {
            fastSkyDriver.enabled = false;
            Debug.Log("Weather_Controller: FastSky_Sun_Color on \"" + timeOfDay.lSun.name + "\" is now driven by the weather system instead.");
        }
    }

    /// <summary>
    /// The weather component that owns the current look. Reading the FastSky cloud values
    /// from here keeps all UpdateAllWeather call sites unchanged.
    /// </summary>
    private Weather_Base GetActiveWeather()
    {
        int index = (int)en_CurrWeather;

        if (index <= (int)WeatherType.RANDOM || index >= (int)WeatherType.NUMBEROFWEATHERTYPES)
            return null;

        if (_cWeatherByType[index] != null)
            return _cWeatherByType[index];

        Weather_Base activeWeather = null;

        switch (en_CurrWeather)
        {
            case WeatherType.SUN: activeWeather = GetComponent<Weather_Sun>(); break;
            case WeatherType.CLOUDY: activeWeather = GetComponent<Weather_Cloudy>(); break;
            case WeatherType.RAIN: activeWeather = GetComponent<Weather_Rain>(); break;
            case WeatherType.THUNDERSTORM: activeWeather = GetComponent<Weather_Thunderstorm>(); break;
            case WeatherType.SNOW: activeWeather = GetComponent<Weather_Snow>(); break;
        }

        _cWeatherByType[index] = activeWeather;
        return activeWeather;
    }

    /// <summary>
    /// Packs the current weather type's FastSky cloud inputs into one struct. Keeping the
    /// packing here means a weather type only has to expose its values, not the property names.
    /// </summary>
    private FastSky_WeatherBridge.CloudSettings BuildCloudSettings(Weather_Base weather, Color cloudColour)
    {
        FastSky_WeatherBridge.CloudSettings clouds = new FastSky_WeatherBridge.CloudSettings();

        clouds.colour = cloudColour;
        clouds.brightness = weather.GetSet_fCloudBrightness;
        clouds.anisotropy = weather.GetSet_fCloudAnisotropy;
        clouds.density = weather.GetSet_fCloudDensity;
        clouds.height = weather.GetSet_fCloudHeight;
        clouds.thickness = weather.GetSet_fCloudThickness;
        clouds.softness = weather.GetSet_fCloudSoftness;
        clouds.speed = weather.GetSet_fCloudSpeed;
        clouds.twirl = weather.GetSet_fCloudTwirl;
        clouds.scale = weather.GetSet_fCloudScale;

        return clouds;
    }

    /// <summary>
    /// Writes the skybox part of the weather. FastSky gets the colours it understands,
    /// the old skyboxes keep working through their original properties.
    /// </summary>
    private void ApplySkybox(ToD_Base timeOfDay, Color skyTint, Color skyGround, Color cloudColor, float fade)
    {
        if (_enResolvedSkyboxMode == SkyboxMode.FASTSKY)
        {
            Material fastSky = _matFastSkyActive != null ? _matFastSkyActive : FastSky_WeatherBridge.Resolve(matSkybox);

            if (fastSky == null)
            {
                if (_bWarnedMissingFastSky == false)
                {
                    _bWarnedMissingFastSky = true;
                    Debug.LogWarning("Weather_Controller: FastSky skybox mode is active but no FastSky material was found. " +
                                     "Assign FastSky/Materials/RealisticSky.mat to the Skybox slot (Window > Rendering > Lighting).");
                }
                return;
            }

            _matFastSkyActive = fastSky;

            // _DayColour replaces the old sky tint.
            // _EveningColour replaces the horizon / ground colour of the procedural skybox,
            // but FastSky only blends it around sunrise and sunset. Outside those timesets it
            // is kept equal to the day colour so a "ground" colour can not leak into a bright
            // day sky or a dark night sky.
            ToD_Base.Timeset timeset = timeOfDay.enCurrTimeset;
            bool isDawnOrDusk = timeset == ToD_Base.Timeset.SUNRISE || timeset == ToD_Base.Timeset.SUNSET;
            Color eveningColour = isDawnOrDusk ? skyGround : skyTint;

            FastSky_WeatherBridge.ApplySky(fastSky, skyTint, eveningColour, fade);

            Weather_Base activeWeather = GetActiveWeather();
            if (activeWeather != null)
            {
                FastSky_WeatherBridge.ApplyClouds(fastSky, BuildCloudSettings(activeWeather, cloudColor), fade);

                FastSky_WeatherBridge.ApplyStars(fastSky, activeWeather.GetSet_fStarBrightness, fade);
            }
            return;
        }

        Material skybox = RenderSettings.skybox;
        if (skybox == null)
            return;

        if (_enResolvedSkyboxMode == SkyboxMode.PROCEDURAL)
        {
            if (skybox.HasProperty(_idProceduralSkyTint))
                skybox.SetColor(_idProceduralSkyTint, Color.Lerp(skybox.GetColor(_idProceduralSkyTint), skyTint, fade));

            if (skybox.HasProperty(_idProceduralGround))
                skybox.SetColor(_idProceduralGround, Color.Lerp(skybox.GetColor(_idProceduralGround), skyGround, fade));
        }
        else if (skybox.HasProperty(_idLegacySkyTint))
        {
            skybox.SetColor(_idLegacySkyTint, Color.Lerp(skybox.GetColor(_idLegacySkyTint), skyTint, fade));
        }
    }

    public void UpdateAllWeather(float sunIntensity, Color sunLightColor, float moonIntensity, Color moonLightColor, Color skyTint, Color skyGround, Color cloudColor, float fogDensity, Color fogColor, float fadeTime)
    {
        if (_bSkyboxModeResolved == false)
            ResolveSkyboxMode();

        ToD_Base timeOfDay = gTimeOfDay != null ? gTimeOfDay.GetComponent<ToD_Base>() : null;
        if (timeOfDay == null)
        {
            Debug.LogWarning("Weather_Controller has no Time of day gameobject assigned, no weather can be applied.");
            return;
        }

        float fade = fadeTime > 0.0f ? Mathf.Clamp01(Time.deltaTime / fadeTime) : 1.0f;

        if (timeOfDay.lSun == null)
        {
            Debug.LogWarning("Weather_Controller has no sun light assigned on the Time of day gameobject, no weather can be applied.");
            return;
        }

        // Light (Directional light, "SUN") settings
        // * We call the sunlight from our TimeOfDay script as this controls most of the sun
        // * FastSky mode scales the intensity because the package is tuned for a much brighter
        //   directional light than the unitless values the weather types were authored with.
        float sunScale = _enResolvedSkyboxMode == SkyboxMode.FASTSKY ? Mathf.Max(0.0f, _fFastSkySunIntensityScale) : 1.0f;
        timeOfDay.lSun.intensity = Mathf.Lerp(timeOfDay.lSun.intensity, sunIntensity * sunScale, fade);
        timeOfDay.lSun.color = Color.Lerp(timeOfDay.lSun.color, sunLightColor, fade);

        // Moon light
        if (timeOfDay.GetSet_bUseMoon == true && timeOfDay.lMoon != null)
        {
            timeOfDay.lMoon.intensity = Mathf.Lerp(timeOfDay.lMoon.intensity, moonIntensity, fade);
            timeOfDay.lMoon.color = Color.Lerp(timeOfDay.lMoon.color, moonLightColor, fade);
        }

        // Skybox settings
        ApplySkybox(timeOfDay, skyTint, skyGround, cloudColor, fade);

        // Cloud settings
        // * FastSky keeps its clouds inside the skybox shader, the separate cloud material is
        //   only used by the legacy / procedural skybox setups.
        if (_enResolvedSkyboxMode != SkyboxMode.FASTSKY)
        {
            if (matClouds != null)
                matClouds.color = Color.Lerp(matClouds.color, cloudColor, fade);
            else
                Debug.LogWarning("We have no cloud material attached to:" + this.gameObject);
        }

        // Fog settings
        RenderSettings.fogDensity = Mathf.Lerp(RenderSettings.fogDensity, fogDensity, fade);
        RenderSettings.fogColor = Color.Lerp(RenderSettings.fogColor, fogColor, fade);

        // Ambient settings
        // * FastSky_Sun_Color faded the ambient with the sun height before it was disabled, so
        //   the controller keeps that curve alive while it owns the sun.
        if (_enResolvedSkyboxMode == SkyboxMode.FASTSKY && _bFastSkyDriveAmbient == true && timeOfDay.lSun != null)
        {
            float sunHeight = Vector3.Dot(-timeOfDay.lSun.transform.forward, Vector3.up);
            float dayAmount = Mathf.Pow(Mathf.Clamp01(sunHeight + 0.9f), 5.0f);
            RenderSettings.ambientIntensity = Mathf.Lerp(_fFastSkyAmbientNight, _fFastSkyAmbientDay, dayAmount);
        }
    }

    /// <summary>
    /// Here we activate the timeset particle (same structrue for deactivating particles)
    /// Steps:
    /// 1. Check if the "Parent" has a particle system
    /// 2. If the parent have a particle system turn that on
    /// 3. If there are more child particle systems turn these on
    /// else
    /// 2. If the parent is NOT a particle system ignore that and go straight to the child objects
    /// 3. Turn these particle emitters on
    /// </summary>
    /// <param name="CurrParticles">Particle system</param>
    public void ActivateTimesetParticle(GameObject CurrParticles)
    {
        SetTimesetParticleEmission(CurrParticles, true);
    }

    /// <summary>
    /// Here we turn off the timeset particle from the previous timeset
    /// </summary>
    /// <param name="CurrParticles">Particle system</param>
    public void DeactivateTimesetParticle(GameObject CurrParticles)
    {
        SetTimesetParticleEmission(CurrParticles, false);
    }

    /// <summary>
    /// Turns emission on / off for a timeset particle root and its children.
    /// "ParticleSystem.enableEmission" was removed from Unity, the emission module is the
    /// supported API since 5.5 (and the only one Unity 6 still compiles).
    /// </summary>
    private void SetTimesetParticleEmission(GameObject particles, bool enabled)
    {
        if (particles == null)
            return;

        ParticleSystem rootParticles = particles.GetComponent<ParticleSystem>();
        if (rootParticles != null)
        {
            ParticleSystem.EmissionModule rootEmission = rootParticles.emission;
            if (rootEmission.enabled != enabled)
                rootEmission.enabled = enabled;
        }

        for (int iii = 0; iii < particles.transform.childCount; ++iii)
        {
            ParticleSystem childParticles = particles.transform.GetChild(iii).gameObject.GetComponent<ParticleSystem>();
            if (childParticles == null)
                continue;

            ParticleSystem.EmissionModule childEmission = childParticles.emission;
            if (childEmission.enabled != enabled)
                childEmission.enabled = enabled;
        }
    }

    public void UseWeatherTypeDebug(int WeatherType)
    {
        if (WeatherType == 0)
            _bChangeWeather = true;
        else
        {
            _iNewWeather = WeatherType;
            _bStartWeatherChange = true;
        }
    }
}

