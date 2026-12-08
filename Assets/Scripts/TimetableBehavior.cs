using System;
using System.Collections.Generic;
using UnityEngine;
using System.Linq;
using TMPro;

public class TrainSchedule
{
    public string source;
    public string dest;
    public string train;
    public TrainSchedule(string source, string dest, string train)
    {
        this.source = source;
        this.dest = dest;
        this.train = train;
    }
}
public class TimetableBehavior : MonoBehaviour
{

    public TextMeshProUGUI sourceTxt;
    public TextMeshProUGUI destTxt;
    public TextMeshProUGUI trainTxt;
    public string currentStation = "Woolwood Way";
    public List<TrainSchedule> trains = new();
    public GameObject stationNames;
    // Start is called once before the first execution of Update after the MonoBehaviour is created
    void Start()
    {
        // 时刻表的随机源也由世界种子决定。
        // 用 new System.Random() 的话两台机器会显示不同的车次和站名
        int worldSeed = BrokenTracks.Net.LobbyState.WorldSeed;

        Rng = new System.Random(worldSeed != 0 ? worldSeed : DefaultSeed);

        for (int i = 0; i < 3; i++)
        {
            AddRandomSchedule();
        }
        for (int i = 0; i < 3; i++)
        {
            AddRandomSchedule(false);
        }
        UpdateStationName();
    }

    public void UpdateStationName()
    {
        foreach (var t in stationNames.GetComponentsInChildren<TextMeshProUGUI>())
        {
            t.text = currentStation;
        }
    }

    public void AddRandomSchedule(bool useCurrentStation = true)
    {
        // 每个字段各自派一个种子，避免同一个 Rng 顺序影响生成结果
        trains.Add(new(
            useCurrentStation ? currentStation : GenerateUnique(1, Rng.Next())[0],
            GenerateUnique(1, Rng.Next())[0],
            "DR" + Rng.Next(999).ToString()
            ));
        sourceTxt.text += trains[trains.Count - 1].source + "\n";
        destTxt.text += trains[trains.Count - 1].dest + "\n";
        trainTxt.text += trains[trains.Count - 1].train + "\n";
    }

    // Update is called once per frame
    void Update()
    {
        
    }

    const int DefaultSeed = 12345;

    /// <summary>
    /// 时刻表用的随机源。种子由世界种子决定，保证每台机器显示同一份车次表。
    /// 不是 readonly——Start 时按实际种子重建一次。
    /// </summary>
    private static System.Random Rng = new System.Random(DefaultSeed);

    private static readonly string[] Prefixes =
    {
        "Ash", "Amber", "Black", "Blue", "Bright", "Cold", "Crook", "Dark", "Deep",
        "East", "Ember", "Fair", "Fern", "Fog", "Frost", "Gold", "Green", "Grey",
        "Grim", "High", "Hollow", "Iron", "Ivy", "Jade", "Lake", "Long", "Low",
        "Mist", "Moon", "North", "Oak", "Old", "Pearl", "Pine", "Quiet", "Raven",
        "Red", "River", "Rose", "Sand", "Shadow", "Silver", "Silent", "Sky",
        "South", "Star", "Stone", "Storm", "Sun", "Swift", "Thorn", "Twilight",
        "West", "White", "Wild", "Willow", "Wind", "Winter", "Wolf", "Wood",
        "Aether", "Crystal", "Dawn", "Dusk", "Elder", "Ghost", "Hazel", "Ivory",
        "Kin", "Lunar", "Maple", "Night", "Sage", "Sparrow", "Steel", "Violet"
    };

    private static readonly string[] Elements =
    {
        "wind", "gate", "stone", "brook", "wood", "field", "water", "fire",
        "earth", "sky", "moon", "star", "leaf", "root", "branch", "hill",
        "vale", "glen", "moor", "heath", "marsh", "creek", "river", "lake",
        "cliff", "shore", "point", "rock", "peak", "ridge", "pass", "haven",
        "port", "mill", "cross", "end", "side", "land", "ford", "bridge",
        "fell", "dale", "mere", "beck", "shaw", "holt", "wick", "thorpe",
        "stead", "bourne", "combe", "ridge", "crest", "hollow", "grove"
    };

    private static readonly string[] Features =
    {
        "Bay", "Gap", "Ford", "Heath", "Moor", "Glen", "Vale", "Creek",
        "Point", "Rock", "Cliff", "Shore", "Marsh", "Field", "Meadow",
        "Wood", "Forest", "Peak", "Ridge", "Pass", "Gate", "Haven", "Port",
        "Hill", "Bridge", "Cross", "End", "Side", "Land", "Reach", "Sound",
        "Inlet", "Cove", "Spur", "Knoll", "Tor", "Fell", "Dale", "Mere",
        "Beck", "Shaw", "Holt", "Wick", "Stead", "Bourne", "Combe", "Crest"
    };

    // Optional pure two-word forms (no compound)
    private static readonly string[] SimpleFirst =
    {
        "Black", "White", "High", "Low", "Old", "New", "East", "West",
        "North", "South", "Great", "Little", "Long", "Short", "Upper", "Lower"
    };

    // ──────────────────────────────────────────────────────────────
    // Generation
    // ──────────────────────────────────────────────────────────────

    public static string Generate()
    {
        return Generate(Rng);
    }

    /// <summary>用给定种子生成一个名字。同一个种子永远得到同一个结果。</summary>
    public static string Generate(int seed)
    {
        return Generate(new System.Random(seed));
    }

    /// <summary>用给定的随机源生成一个名字。</summary>
    public static string Generate(System.Random rng)
    {
        // Weighted patterns for variety
        int roll = rng.Next(100);

        if (roll < 70)
        {
            // Most common: Compound + Feature  →  "Crookwind Bay"
            string prefix = Prefixes[rng.Next(Prefixes.Length)];
            string element = Elements[rng.Next(Elements.Length)];
            string feature = Features[rng.Next(Features.Length)];
            return $"{prefix}{element} {feature}";
        }
        else if (roll < 90)
        {
            // Simple two-word  →  "Sand Gap", "Black Moor"
            string first = SimpleFirst[rng.Next(SimpleFirst.Length)];
            string feature = Features[rng.Next(Features.Length)];
            return $"{first} {feature}";
        }
        else
        {
            // Rare pure compound without feature  →  "Thornmoor", "Sandgate"
            string prefix = Prefixes[rng.Next(Prefixes.Length)];
            string element = Elements[rng.Next(Elements.Length)];
            return $"{prefix}{element}";
        }
    }

    /// <summary>
    /// 生成一组不重名的车站名。
    ///
    /// 结果只取决于 seed，不依赖调用顺序、进程启动时间或 HashSet 的迭代顺序。
    /// 多人模式下每台机器必须拿到同一批名字。
    /// </summary>
    public static List<string> GenerateUnique(int count, int seed, int maxAttemptsMultiplier = 20)
    {
        var rng = new System.Random(seed);

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int attempts = 0;
        int maxAttempts = count * maxAttemptsMultiplier;

        while (names.Count < count && attempts < maxAttempts)
        {
            names.Add(Generate(rng));
            attempts++;
        }

        // HashSet 的迭代顺序不保证，按名字排序让结果完全确定
        return names.OrderBy(n => n, StringComparer.Ordinal).ToList();
    }
}
