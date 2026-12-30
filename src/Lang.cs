using System.Collections.Generic;

namespace DroneCoverage
{
    public enum Language { English, Chinese, Turkish }

    // The upgrades' texts; the English text is the key. Item and recipe names are the game's.
    public static class Lang
    {
        public static Language Current = Language.English;

        // English -> { Chinese, Turkish }
        static readonly Dictionary<string, string[]> texts = new Dictionary<string, string[]>
        {
            ["Drone Coverage"] = new[] { "无人机覆盖范围", "Drone Kapsama Alanı" },
            ["Widens the area the construction and repair drones of the mecha and of battlefield analysis bases cover, by 25% of the original range per stage. Stage 10 lets them work across the whole planet."] = new[] { "每一级使机甲和战场分析基站的建设与维修无人机的覆盖范围扩大原范围的 25%。第 10 级可在整个星球上工作。", "Mekanın ve savaş alanı analiz üslerinin inşa ve onarım dronlarının kapsadığı alanı her aşamada özgün menzilin %25'i kadar genişletir. 10. aşamada bütün gezegende çalışırlar." },
            ["Construction and repair drones cover a wider area."] = new[] { "建设与维修无人机的覆盖范围更大。", "İnşa ve onarım dronları daha geniş bir alanı kapsar." },
            ["Drone Coverage: Planet-wide"] = new[] { "无人机覆盖范围：全星球", "Drone Kapsama Alanı: Bütün Gezegen" },
            ["Construction and repair drones now cover the whole planet."] = new[] { "建设与维修无人机现已覆盖整个星球。", "İnşa ve onarım dronları artık bütün gezegeni kapsıyor." },
        };

        public static string T(string english)
        {
            int idx = (int)Current - 1;
            return idx >= 0 && texts.TryGetValue(english, out var t) && idx < t.Length ? t[idx] : english;
        }

        public static string F(string english, params object[] args) => string.Format(System.Globalization.CultureInfo.InvariantCulture, T(english), args);

        public static IEnumerable<KeyValuePair<string, string[]>> All => texts;
    }
}
