using System;
using System.Collections.Generic;
using System.IO;
using CraftGate.Models;
using Newtonsoft.Json;

namespace CraftGate.Services
{
    /// <summary>
    /// 自定义启动项独立存储：.CG/Config/CustomLaunchOptions.json
    /// （不塞在 settings.json 里，方便用户直接编辑/备份）
    /// </summary>
    public static class CustomLaunchOptionsStore
    {
        public static string FilePath => Path.Combine(PathManager.ConfigDir, "CustomLaunchOptions.json");

        public static List<CustomLaunchOption> Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return new List<CustomLaunchOption>();
                var list = JsonConvert.DeserializeObject<List<CustomLaunchOption>>(File.ReadAllText(FilePath));
                return list ?? new List<CustomLaunchOption>();
            }
            catch { return new List<CustomLaunchOption>(); }
        }

        public static void Save(List<CustomLaunchOption> list)
        {
            try
            {
                Directory.CreateDirectory(PathManager.ConfigDir);
                File.WriteAllText(FilePath, JsonConvert.SerializeObject(list ?? new List<CustomLaunchOption>(), Formatting.Indented));
            }
            catch { }
        }
    }
}
