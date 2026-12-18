using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace CalradiaProgression
{
    [DataContract]
    internal sealed class XpSettings
    {
        public static readonly int[] Rates = { 1, 2, 3, 5, 10 };
        public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "Mount and Blade II Bannerlord", "CoopData", "CoopChinese.json");

        [DataMember(IsRequired = true)] public int PlayerXpRate = 1;
        [DataMember(IsRequired = true)] public int TroopXpRate = 1;
        [DataMember] public bool IncludeClanHeroes;
        public static bool Valid(int value) => Array.IndexOf(Rates, value) >= 0;
        public void Validate()
        {
            if (!Valid(PlayerXpRate) || !Valid(TroopXpRate))
                throw new InvalidDataException("倍率可选 1、2、3、5 或 10。");
        }
        public static XpSettings Load(string path)
        {
            if (!File.Exists(path)) return new XpSettings();
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                if (file.Length > 16384) throw new InvalidDataException("经验配置文件过大。");
                var settings = (XpSettings)new DataContractJsonSerializer(typeof(XpSettings)).ReadObject(file);
                if (settings == null) throw new InvalidDataException("经验配置为空。");
                settings.Validate();
                return settings;
            }
        }
        public void Save(string path)
        {
            Validate();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = File.Create(temp))
                    new DataContractJsonSerializer(typeof(XpSettings)).WriteObject(file, this);
                if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        public override string ToString() => $"玩家技能 {PlayerXpRate} 倍，士兵 {TroopXpRate} 倍，同伴和家人{(IncludeClanHeroes ? "跟随玩家" : "保持原速")}";
    }
}
