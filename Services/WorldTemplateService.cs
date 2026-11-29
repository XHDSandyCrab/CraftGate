using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using fNbt;
using Newtonsoft.Json.Linq;

namespace CraftGate.Services
{
    public static class WorldTemplateService
    {
        // 👇 彻底修改：不再做大版本分组，直接精确到版本号，比如 .CG/Templates/1.21.10/
        private static string GetTemplateDir(string version)
        {
            string dir = Path.Combine(PathManager.LauncherDir, "Templates", version);
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static bool HasTemplate(string version)
        {
            string templateDir = GetTemplateDir(version);
            return File.Exists(Path.Combine(templateDir, "level.dat"));
        }

        public static string ExtractLatestSaveAsTemplate(string version, string savesDir)
        {
            try
            {
                if (!Directory.Exists(savesDir)) return "未找到存档目录";

                // 找最新修改且包含 level.dat 的世界文件夹
                var latestWorldDir = new DirectoryInfo(savesDir).GetDirectories()
                    .Where(d => File.Exists(Path.Combine(d.FullName, "level.dat")))
                    .OrderByDescending(d => d.LastWriteTime)
                    .FirstOrDefault();

                if (latestWorldDir == null) return "未找到有效存档";

                string sourceLevelDat = Path.Combine(latestWorldDir.FullName, "level.dat");
                string templateDir = GetTemplateDir(version);
                Directory.CreateDirectory(templateDir);
                string destLevelDat = Path.Combine(templateDir, "level.dat");

                File.Copy(sourceLevelDat, destLevelDat, true);
                return null; // 返回 null 表示成功
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        /// <summary>
        /// 在该版本的所有账户存档里找一个游戏自己创建的完整 level.dat 当模板。
        /// 排除 NewWorld_*（那是我们用不完整模板生成的坏世界）。
        /// </summary>
        private static string FindRealSaveLevelDat(string version)
        {
            try
            {
                string versionDir = PathManager.GetIsolatedGameDir(version);
                string accountsRoot = Path.Combine(versionDir, "accounts");
                var candidates = new System.Collections.Generic.List<string>();

                if (Directory.Exists(accountsRoot))
                    candidates.AddRange(Directory.GetFiles(accountsRoot, "level.dat", SearchOption.AllDirectories));
                // 非隔离模式：版本目录下的 saves
                candidates.AddRange(Directory.GetFiles(Path.Combine(versionDir, "saves"), "level.dat", SearchOption.AllDirectories));
                // 全局 saves
                candidates.AddRange(Directory.GetFiles(Path.Combine(PathManager.GameDir, "saves"), "level.dat", SearchOption.AllDirectories));

                try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CraftGate_world.log"),
                    $"{DateTime.Now:HH:mm:ss} FindRealSave({version}): versionsDir={PathManager.GetIsolatedGameDir(version)}, 候选数={candidates.Count}\n"); } catch { }

                foreach (string candidate in candidates
                    .Where(f => !Path.GetFileName(Path.GetDirectoryName(f)).StartsWith("NewWorld_", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => new FileInfo(f).Length)) // 越大越完整
                {
                    try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CraftGate_world.log"),
                        $"{DateTime.Now:HH:mm:ss} 候选真实存档: {candidate} 大小={new FileInfo(candidate).Length}\n"); } catch { }
                    // 直接用真实存档的level.dat当模板（它是游戏自己生成的，一定完整合法）
                    if (new FileInfo(candidate).Length > 100) return candidate;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// MC 版本 → DataVersion 数值（写进 level.dat，MC 靠它识别世界格式；缺失会报 Unknown data version: 0）。
        /// 数值查自 Minecraft Wiki / mctoolbox。新增版本时在这里补一行即可。
        /// </summary>
        private static int GetDataVersion(string version)
        {
            string v = version == null ? "" : version.Split('-')[0].Trim();
            var map = new System.Collections.Generic.Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                { "26.3", 5023 }, { "26.2", 4903 }, { "26.1.2", 4790 }, { "26.1.1", 4788 }, { "26.1", 4786 },
                { "1.21.11", 4671 }, { "1.21.10", 4556 }, { "1.21.9", 4554 }, { "1.21.8", 4440 },
                { "1.21.7", 4438 }, { "1.21.6", 4435 }, { "1.21.5", 4325 }, { "1.21.4", 4189 },
                { "1.21.3", 4082 }, { "1.21.2", 4080 }, { "1.21.1", 3955 }, { "1.21", 3953 },
                { "1.20.6", 3839 }, { "1.20.5", 3837 }, { "1.20.4", 3700 }, { "1.20.3", 3698 },
                { "1.20.2", 3578 }, { "1.20.1", 3465 }, { "1.20", 3463 },
                { "1.19.4", 3337 }, { "1.19.3", 3218 }, { "1.19.2", 3120 }, { "1.19.1", 3117 }, { "1.19", 3105 },
                { "1.18.2", 2975 }, { "1.18.1", 2865 }, { "1.18", 2860 },
                { "1.17.1", 2730 }, { "1.17", 2724 }, { "1.16.5", 2586 }, { "1.16.4", 2584 },
                { "1.16.3", 2580 }, { "1.16.2", 2578 }, { "1.16.1", 2567 }, { "1.16", 2566 },
                { "1.15.2", 2230 }, { "1.15.1", 2227 }, { "1.15", 2225 }, { "1.14.4", 1976 },
                { "1.14.3", 1968 }, { "1.14.2", 1963 }, { "1.14.1", 1957 }, { "1.14", 1952 },
                { "1.13.2", 1631 }, { "1.13.1", 1628 }, { "1.13", 1519 }, { "1.12.2", 1343 }
            };
            if (map.TryGetValue(v, out int dv)) return dv;
            // 未知版本：给一个较新的值，MC 会尽量按新格式读取（总比 0 好）
            return 5023;
        }

        /// <summary>
        /// 确保模板存在：没有模板时，用 fNbt 代码生成一个最小合法的世界 level.dat。
        /// 写入正确的 DataVersion（MC 靠它识别世界格式，缺失会报 Unknown data version: 0）。
        /// </summary>
        public static void EnsureTemplate(string version, bool forceRegenerate = false)
        {
            string templateDir = GetTemplateDir(version);
            string templateLevelDat = Path.Combine(templateDir, "level.dat");
            // 旧模板(没有DataVersion)需要重建：检查文件里是否含 DataVersion 标签
            bool needRegen = forceRegenerate || !File.Exists(templateLevelDat);
            if (!forceRegenerate && File.Exists(templateLevelDat))
            {
                try
                {
                    var check = new NbtFile(templateLevelDat);
                    // 手搓模板压缩后只有几十字节；真实存档模板几百字节。遇到手搓的就重新提取真实模板。
                    bool tooSmall = new FileInfo(templateLevelDat).Length < 150;
                    needRegen = tooSmall || check.RootTag["Data"]?["DataVersion"] == null;
                }
                catch { needRegen = true; }
            }

            try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CraftGate_world.log"),
                $"{DateTime.Now:HH:mm:ss} EnsureTemplate({version}): needRegen={needRegen}, 模板大小={(File.Exists(templateLevelDat) ? new FileInfo(templateLevelDat).Length : 0)}\n"); } catch { }

            // 【优先】从游戏里真实存在的存档提取完整 level.dat 当模板（最早正常的流程）。
            // 真实存档有 MC 需要的全部字段(dimensions/世界生成设置等)，手搓的最小模板永远不完整。
            if (needRegen)
            {
                string realSave = FindRealSaveLevelDat(version);
                if (!string.IsNullOrEmpty(realSave))
                {
                    try
                    {
                        Directory.CreateDirectory(templateDir);
                        File.Copy(realSave, templateLevelDat, true);
                        try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CraftGate_world.log"),
                            $"{DateTime.Now:HH:mm:ss} 模板从真实存档提取: {realSave}\n"); } catch { }
                        return; // 用真实存档模板，成功
                    }
                    catch { }
                }
            }
            if (!needRegen) return; // 有合法用户模板就不覆盖

            try
            {
                // 最小 Data 复合标签——MC 会用默认值补全其余字段
                var data = new NbtCompound("Data");
                // 【关键】DataVersion：MC 靠它识别世界格式，缺失报 "Unknown data version: 0"
                data.Add(new NbtInt("DataVersion", GetDataVersion(version)));
                data.Add(new NbtString("LevelName", "New World"));
                data.Add(new NbtLong("RandomSeed", DateTime.UtcNow.Ticks));
                data.Add(new NbtInt("GameType", 0));
                data.Add(new NbtByte("hardcore", 0));
                data.Add(new NbtLong("Time", 0));
                data.Add(new NbtLong("DayTime", 0));
                data.Add(new NbtInt("SpawnX", 0));
                data.Add(new NbtInt("SpawnY", 64));
                data.Add(new NbtInt("SpawnZ", 0));
                data.Add(new NbtByte("initialized", 0));
                data.Add(new NbtByte("allowCommands", 1));
                data.Add(new NbtByte("SpawnForced", 0));
                data.Add(new NbtByte("Difficulty", 2));
                data.Add(new NbtByte("DifficultyLocked", 0));

                // WorldGenSettings：新版 MC 必需
                var worldGen = new NbtCompound("WorldGenSettings");
                worldGen.Add(new NbtLong("seed", DateTime.UtcNow.Ticks));
                worldGen.Add(new NbtString("generatorName", "minecraft:noise"));
                data.Add(worldGen);

                // fNbt要求根标签必须命名；MC 的 level.dat 根标签名就是空字符串 ""
                var root = new NbtCompound("");
                root.Add(data);
                var file = new NbtFile(root);
                file.SaveToFile(templateLevelDat, NbtCompression.GZip);
                try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CraftGate_world.log"),
                    $"{DateTime.Now:HH:mm:ss} 模板已生成: {templateLevelDat} ({new FileInfo(templateLevelDat).Length}字节)\n"); } catch { }
            }
            catch (Exception ex)
            {
                try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CraftGate_world.log"),
                    $"{DateTime.Now:HH:mm:ss} 模板生成异常({version}): {ex}\n"); } catch { }
                throw new Exception("生成世界模板失败: " + ex.Message);
            }
        }

        public static string CreateQuickPlayWorld(string version, string savesDir, string worldName, string userSeed, int gameType, bool hardcore, string generator)
        {
            try
            {
                // 【自动释放模板】没有模板就用代码生成最小通用模板（无版本限制）
                EnsureTemplate(version);
                string templateDir = GetTemplateDir(version);
                string templateLevelDat = Path.Combine(templateDir, "level.dat");

                if (!File.Exists(templateLevelDat))
                    throw new Exception("模板缺失");

                string newWorldPath = Path.Combine(savesDir, worldName);
                if (Directory.Exists(newWorldPath)) Directory.Delete(newWorldPath, true);
                Directory.CreateDirectory(newWorldPath);

                string newLevelDat = Path.Combine(newWorldPath, "level.dat");
                File.Copy(templateLevelDat, newLevelDat, true);

                var file = new NbtFile();
                file.LoadFromFile(newLevelDat);

                var dataTag = file.RootTag.Get<NbtCompound>("Data");
                if (dataTag != null)
                {
                    var levelNameTag = dataTag.Get<NbtString>("LevelName");
                    if (levelNameTag != null) levelNameTag.Value = worldName;

                    var gameTypeTag = dataTag.Get<NbtInt>("GameType");
                    if (gameTypeTag != null) gameTypeTag.Value = gameType;

                    var hardcoreTag = dataTag.Get<NbtByte>("hardcore");
                    if (hardcoreTag != null) hardcoreTag.Value = (byte)(hardcore ? 1 : 0);

                    var timeTag = dataTag.Get<NbtLong>("Time");
                    if (timeTag != null) timeTag.Value = 0;
                    var dayTimeTag = dataTag.Get<NbtLong>("DayTime");
                    if (dayTimeTag != null) dayTimeTag.Value = 0;

                    dataTag.Remove("Player");
                    dataTag.Remove("SpawnX");
                    dataTag.Remove("SpawnY");
                    dataTag.Remove("SpawnZ");

                    var initTag = dataTag.Get<NbtByte>("initialized");
                    if (initTag != null) initTag.Value = 0;
                    else dataTag.Add(new NbtByte("initialized", 0));

                    long finalSeed;
                    if (string.IsNullOrEmpty(userSeed))
                    {
                        var rand = new Random();
                        finalSeed = ((long)rand.Next() << 32) | (uint)rand.Next();
                    }
                    else if (long.TryParse(userSeed, out long parsedSeed))
                    {
                        finalSeed = parsedSeed;
                    }
                    else
                    {
                        finalSeed = userSeed.GetHashCode();
                    }

                    var randomSeedTag = dataTag.Get<NbtLong>("RandomSeed");
                    if (randomSeedTag != null) randomSeedTag.Value = finalSeed;
                    else dataTag.Add(new NbtLong("RandomSeed", finalSeed));

                    var worldGen = dataTag.Get<NbtCompound>("WorldGenSettings");
                    if (worldGen != null)
                    {
                        var seedTag = worldGen.Get<NbtLong>("seed");
                        if (seedTag != null) seedTag.Value = finalSeed;
                        else worldGen.Add(new NbtLong("seed", finalSeed));

                        if (!string.IsNullOrEmpty(generator))
                        {
                            var genTag = worldGen.Get<NbtString>("generatorName");
                            if (genTag != null) genTag.Value = generator;
                            else worldGen.Add(new NbtString("generatorName", generator));
                        }
                    }
                }

                file.SaveToFile(newLevelDat, NbtCompression.GZip);
                return worldName;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"世界创建失败: {ex.Message}");
                return null;
            }
        }
    }
}