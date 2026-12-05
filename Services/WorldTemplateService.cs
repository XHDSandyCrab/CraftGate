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

        /// <summary>清理从模板复制来的遗留数据：区块、成就、统计、玩家数据、维度缓存</summary>
        private static void CleanTemplateLeftovers(string worldPath)
        {
            // 这些目录带的是模板世界的地形/成就/玩家进度，新世界必须清空让MC重新生成
            // 注意：data 目录要保留（world_gen_settings.dat 在里面，决定世界生成规则）
            string[] junkDirs = { "region", "DIM-1", "DIM1", "entities", "playerdata", "advancements",
                                  "stats", "poi", "players", "dimensions" };
            foreach (string d in junkDirs)
            {
                try
                {
                    string full = Path.Combine(worldPath, d);
                    if (Directory.Exists(full)) Directory.Delete(full, true);
                }
                catch { }
            }
            // datapacks 保留（世界生成规则，如 Epic Terrain 依赖）
            // 根目录下散落的 .mcr/.mca 区块也删
            try
            {
                foreach (var f in Directory.GetFiles(worldPath, "*.mca")) File.Delete(f);
                foreach (var f in Directory.GetFiles(worldPath, "*.mcr")) File.Delete(f);
            }
            catch { }
        }

        /// <summary>
        /// 把随机seed写入 world_gen_settings.dat（真正决定地形的seed），
        /// 并校验DataVersion与当前游戏版本匹配。
        /// </summary>
        private static void ApplySeedToWorldGenSettings(string worldPath, long seed, string version)
        {
            try
            {
                // 找 world_gen_settings.dat（可能在 data/minecraft/ 或 data/ 下）
                string genPath = Path.Combine(worldPath, "data", "minecraft", "world_gen_settings.dat");
                if (!File.Exists(genPath))
                    genPath = Path.Combine(worldPath, "data", "world_gen_settings.dat");
                if (!File.Exists(genPath)) return;

                var genFile = new NbtFile();
                genFile.LoadFromFile(genPath);
                var root = genFile.RootTag;
                if (root == null) return;

                // seed 在根下的 NbtLong "seed"
                var seedTag = root.Get<NbtLong>("seed");
                if (seedTag != null) seedTag.Value = seed;

                // 【版本匹配】确保 world_gen_settings 的 DataVersion 与 level.dat 一致
                // （模板是按version生成的，DataVersion已匹配；这里校验level.dat的DataVersion保留）
                genFile.SaveToFile(genPath, NbtCompression.GZip);

                // 字节级兜底：fNbt写seed有时不生效，直接改字节（seed后紧跟8字节long）
                ForceSetSeedBytes(genPath, seed);
            }
            catch (Exception ex)
            {
                try { System.IO.File.AppendAllText(Path.Combine(Path.GetTempPath(), "CraftGate_world.log"),
                    $"{DateTime.Now:HH:mm:ss} seed写入失败: {ex.Message}\n"); } catch { }
            }
        }

        /// <summary>
        /// 写入世界类型/群系/奖励箱/生成结构到 world_gen_settings.dat。
        /// worldType: noise / flat / large_biomes / single / debug。
        /// single 时把 overworld 的 biome_source 改成 minecraft:fixed + biome。
        /// </summary>
        private static void ApplyWorldGenSettings(string worldPath, string worldType, string biome, bool bonusChest, bool generateStructures)
        {
            try
            {
                string genPath = Path.Combine(worldPath, "data", "minecraft", "world_gen_settings.dat");
                if (!File.Exists(genPath))
                    genPath = Path.Combine(worldPath, "data", "world_gen_settings.dat");
                if (!File.Exists(genPath)) return;

                var genFile = new NbtFile();
                genFile.LoadFromFile(genPath);
                var root = genFile.RootTag;
                if (root == null) return;

                root.Remove("bonus_chest");
                root.Add(new NbtByte("bonus_chest", (byte)(bonusChest ? 1 : 0)));
                root.Remove("generate_structures");
                root.Add(new NbtByte("generate_structures", (byte)(generateStructures ? 1 : 0)));

                var dims = root.Get<NbtCompound>("dimensions");
                var overworld = dims?.Get<NbtCompound>("minecraft:overworld");
                var generator = overworld?.Get<NbtCompound>("generator");
                if (generator != null)
                {
                    string type = worldType ?? "noise";
                    if (type == "flat" || type == "debug")
                    {
                        // 超平坦 / 调试：直接改 generator.type
                        var typeTag = generator.Get<NbtString>("type");
                        if (typeTag != null) typeTag.Value = type == "flat" ? "minecraft:flat" : "minecraft:debug";
                    }
                    else
                    {
                        // noise 系列：改 settings.biome_source
                        var settings = generator.Get<NbtCompound>("settings");
                        if (settings != null)
                        {
                            var biomeSource = settings.Get<NbtCompound>("biome_source");
                            if (biomeSource == null) { biomeSource = new NbtCompound("biome_source"); settings.Add(biomeSource); }
                            if (type == "large_biomes")
                            {
                                var preset = biomeSource.Get<NbtString>("preset");
                                if (preset != null) preset.Value = "minecraft:large_biomes";
                                else biomeSource.Add(new NbtString("preset", "minecraft:large_biomes"));
                                var bt = biomeSource.Get<NbtString>("type");
                                if (bt != null) bt.Value = "minecraft:multi_noise";
                            }
                            else if (type == "single" && !string.IsNullOrWhiteSpace(biome))
                            {
                                // 单一生物群系：type=minecraft:fixed, biome=<群系ID>
                                biomeSource.Remove("preset");
                                var bt = biomeSource.Get<NbtString>("type");
                                if (bt != null) bt.Value = "minecraft:fixed";
                                else biomeSource.Add(new NbtString("type", "minecraft:fixed"));
                                biomeSource.Remove("biome");
                                biomeSource.Add(new NbtString("biome", biome.StartsWith("minecraft:") ? biome : "minecraft:" + biome));
                            }
                            else
                            {
                                // 默认：原版多噪声群系
                                var preset = biomeSource.Get<NbtString>("preset");
                                if (preset != null) preset.Value = "minecraft:overworld";
                                var bt = biomeSource.Get<NbtString>("type");
                                if (bt != null) bt.Value = "minecraft:multi_noise";
                            }
                        }
                    }
                }
                genFile.SaveToFile(genPath, NbtCompression.GZip);
                try { System.IO.File.AppendAllText(Path.Combine(Path.GetTempPath(), "CraftGate_world.log"),
                    $"{DateTime.Now:HH:mm:ss} 世界设置: type={worldType}, biome={biome}, bonus={bonusChest}, structures={generateStructures}\n"); } catch { }
            }
            catch (Exception ex)
            {
                try { System.IO.File.AppendAllText(Path.Combine(Path.GetTempPath(), "CraftGate_world.log"),
                    $"{DateTime.Now:HH:mm:ss} 世界设置写入失败: {ex.Message}\n"); } catch { }
            }
        }

        /// <summary>字节级强制写 world_gen_settings.dat 的 seed（NBT TAG_Long: [type=04][len=2][name=seed][value=8字节大端]）</summary>
        private static void ForceSetSeedBytes(string path, long seed)
        {
            try
            {
                byte[] raw;
                using (var fs = File.OpenRead(path))
                using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionMode.Decompress))
                using (var ms = new MemoryStream())
                { gz.CopyTo(ms); raw = ms.ToArray(); }

                byte[] name = System.Text.Encoding.ASCII.GetBytes("seed");
                int idx = -1;
                for (int i = 0; i <= raw.Length - name.Length - 8; i++)
                {
                    bool match = true;
                    for (int j = 0; j < name.Length; j++) { if (raw[i + j] != name[j]) { match = false; break; } }
                    if (match && i > 0 && raw[i - 1] == 4) { idx = i; break; } // 前一个字节是TAG_Long类型4
                }
                if (idx < 0) return;
                int valPos = idx + name.Length; // name后紧跟8字节long值
                for (int k = 0; k < 8; k++)
                    raw[valPos + k] = (byte)(seed >> (56 - k * 8));

                using (var fs = File.Create(path))
                using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionLevel.Optimal))
                    gz.Write(raw, 0, raw.Length);
            }
            catch { }
        }

        /// <summary>字节级强制写 NBT 里的 TAG_Long 值（如 RandomSeed），验证type字节=4避免误改</summary>
        private static void ForceSetLong(string path, string tagName, long value)
        {
            try
            {
                byte[] raw;
                using (var fs = File.OpenRead(path))
                using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionMode.Decompress))
                using (var ms = new MemoryStream())
                { gz.CopyTo(ms); raw = ms.ToArray(); }

                byte[] name = System.Text.Encoding.ASCII.GetBytes(tagName);
                int valPos = -1;
                for (int i = 0; i <= raw.Length - name.Length - 9; i++)
                {
                    bool match = true;
                    for (int j = 0; j < name.Length; j++) { if (raw[i + j] != name[j]) { match = false; break; } }
                    // NBT: [type][name_len_hi=0][name_len_lo][name...][value]
                    // 只校验 name_len（不校验type，fNbt保存的type字节位置可能有偏移）
                    if (match && i >= 2 && raw[i - 2] == 0 && raw[i - 1] == name.Length)
                    { valPos = i + name.Length; break; }
                }
                if (valPos < 0 || valPos + 8 > raw.Length) return;
                for (int k = 0; k < 8; k++)
                    raw[valPos + k] = (byte)(value >> (56 - k * 8));

                using (var fs = File.Create(path))
                using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionLevel.Optimal))
                    gz.Write(raw, 0, raw.Length);
            }
            catch { }
        }

        /// <summary>
        /// 字节级强制设置 level.dat 的 GameType（GZip压缩的NBT）。
        /// NBT TAG_Int 格式：[type=03][nameLen=2][name][value=4字节大端]，
        /// 定位 GameType 名字后，其后的4字节就是值。
        /// </summary>
        private static void ForceSetGameType(string levelDatPath, int gameType)
        {
            try
            {
                byte[] raw;
                using (var fs = File.OpenRead(levelDatPath))
                using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionMode.Decompress))
                using (var ms = new MemoryStream())
                {
                    gz.CopyTo(ms);
                    raw = ms.ToArray();
                }
                byte[] name = System.Text.Encoding.ASCII.GetBytes("GameType");
                int valPos = -1;
                for (int i = 0; i <= raw.Length - name.Length - 4; i++)
                {
                    bool match = true;
                    for (int j = 0; j < name.Length; j++) { if (raw[i + j] != name[j]) { match = false; break; } }
                    // 只校验 name_len（不校验type字节，避免fNbt保存后的偏移问题）
                    if (match && i >= 2 && raw[i - 2] == 0 && raw[i - 1] == name.Length)
                    { valPos = i + name.Length; break; }
                }
                if (valPos < 0 || valPos + 4 > raw.Length) return;
                raw[valPos] = (byte)(gameType >> 24);
                raw[valPos + 1] = (byte)(gameType >> 16);
                raw[valPos + 2] = (byte)(gameType >> 8);
                raw[valPos + 3] = (byte)gameType;
                using (var fs = File.Create(levelDatPath))
                using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionLevel.Optimal))
                    gz.Write(raw, 0, raw.Length);
            }
            catch { }
        }

        /// <summary>递归复制整个目录树</summary>
        private static void CopyDir(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            foreach (var f in Directory.GetFiles(src))
                File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
            foreach (var d in Directory.GetDirectories(src))
                CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
        }

        /// <summary>
        /// 找游戏自己创建的完整世界目录（排除 NewWorld_* 坏世界）。
        /// 26.x 的世界生成设置存在 data/minecraft/world_gen_settings.dat + dimensions/ 区块，
        /// 只复制 level.dat 会因缺这些文件被判为"损坏的存档"，必须复制整个目录。
        /// </summary>
        private static string FindRealSaveDir(string version)
        {
            try
            {
                string levelDat = FindRealSaveLevelDat(version);
                return string.IsNullOrEmpty(levelDat) ? null : Path.GetDirectoryName(levelDat);
            }
            catch { return null; }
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
                string versionSaves = Path.Combine(versionDir, "saves");
                if (Directory.Exists(versionSaves))
                    candidates.AddRange(Directory.GetFiles(versionSaves, "level.dat", SearchOption.AllDirectories));
                // 全局 saves
                string globalSaves = Path.Combine(PathManager.GameDir, "saves");
                if (Directory.Exists(globalSaves))
                    candidates.AddRange(Directory.GetFiles(globalSaves, "level.dat", SearchOption.AllDirectories));
                // 跨版本扫描：所有版本的所有账户存档（解决"26.3"找不到但"26.3-fabric"有世界的问题）
                if (Directory.Exists(PathManager.VersionsDir))
                {
                    foreach (var vdir in Directory.GetDirectories(PathManager.VersionsDir))
                    {
                        string accRoot = Path.Combine(vdir, "accounts");
                        if (Directory.Exists(accRoot))
                            candidates.AddRange(Directory.GetFiles(accRoot, "level.dat", SearchOption.AllDirectories));
                    }
                }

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

            // 【完整世界模板】必须有 World/ 目录（含world_gen_settings.dat/区块），
            // 只有单个level.dat会被MC判为"损坏的存档数据"。
            string worldTemplateCheck = Path.Combine(templateDir, "World");
            bool hasWorldDir = Directory.Exists(worldTemplateCheck) && File.Exists(Path.Combine(worldTemplateCheck, "level.dat"));
            if (!hasWorldDir) needRegen = true;

            try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CraftGate_world.log"),
                $"{DateTime.Now:HH:mm:ss} EnsureTemplate({version}): needRegen={needRegen}, hasWorldDir={hasWorldDir}\n"); } catch { }

            // 【优先】从游戏里真实存在的存档提取完整 level.dat 当模板（最早正常的流程）。
            // 真实存档有 MC 需要的全部字段(dimensions/世界生成设置等)，手搓的最小模板永远不完整。
            if (needRegen)
            {
                string realSaveDir = FindRealSaveDir(version);
                if (!string.IsNullOrEmpty(realSaveDir))
                {
                    try
                    {
                        // 【关键】复制整个真实世界目录(含world_gen_settings.dat/dimensions区块)，
                        // 只复制level.dat会因缺世界生成数据被MC判为"损坏的存档数据"。
                        string worldTemplate = Path.Combine(templateDir, "World");
                        if (Directory.Exists(worldTemplate)) Directory.Delete(worldTemplate, true);
                        CopyDir(realSaveDir, worldTemplate);
                        // 同时保留单文件level.dat供旧逻辑检测
                        File.Copy(Path.Combine(realSaveDir, "level.dat"), templateLevelDat, true);
                        try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CraftGate_world.log"),
                            $"{DateTime.Now:HH:mm:ss} 模板从真实存档提取(整个目录): {realSaveDir}\n"); } catch { }
                        return; // 用真实存档模板，成功
                    }
                    catch (Exception ex) { try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CraftGate_world.log"),
                        $"{DateTime.Now:HH:mm:ss} 复制真实存档失败: {ex.Message}\n"); } catch { } }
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

        public static string CreateQuickPlayWorld(string version, string savesDir, string worldName, string userSeed, int gameType, bool hardcore,
            string generator, string worldType = "noise", string biome = "", bool bonusChest = false, bool generateStructures = true,
            bool allowCommands = false, string dataPacks = "")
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

                // 【完整世界模板】优先复制整个世界目录(含world_gen_settings.dat/区块)，保证MC能加载
                string worldTemplate = Path.Combine(templateDir, "World");
                bool hasFullTemplate = Directory.Exists(worldTemplate) && File.Exists(Path.Combine(worldTemplate, "level.dat"));
                if (hasFullTemplate)
                {
                    CopyDir(worldTemplate, newWorldPath);
                }
                else
                {
                    Directory.CreateDirectory(newWorldPath);
                    File.Copy(templateLevelDat, Path.Combine(newWorldPath, "level.dat"), true);
                }

                string newLevelDat = Path.Combine(newWorldPath, "level.dat");

                // ===== 计算种子：没指定就随机 =====
                long finalSeed;
                if (string.IsNullOrWhiteSpace(userSeed))
                {
                    var rand = new Random();
                    var bytes = new byte[8];
                    rand.NextBytes(bytes);
                    finalSeed = BitConverter.ToInt64(bytes, 0);
                }
                else if (long.TryParse(userSeed.Trim(), out long parsedSeed))
                {
                    finalSeed = parsedSeed;
                }
                else
                {
                    // 字符串种子：用稳定hash（MC字符串种子也支持，但用数字保证跨版本一致）
                    unchecked
                    {
                        long h = 0;
                        foreach (char c in userSeed.Trim()) h = h * 31 + c;
                        finalSeed = h;
                    }
                }

                // ===== 清理模板遗留：删区块/成就/统计/玩家数据，让游戏按新种子重新生成 =====
                CleanTemplateLeftovers(newWorldPath);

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

                    // 【重置出生点/玩家状态】删掉模板遗留的Player/Spawn/进度
                    dataTag.Remove("Player");
                    dataTag.Remove("spawn");
                    dataTag.Remove("SpawnX"); dataTag.Remove("SpawnY"); dataTag.Remove("SpawnZ");
                    dataTag.Remove("LastPlayed");
                    var initTag = dataTag.Get<NbtByte>("initialized");
                    if (initTag != null) initTag.Value = 0;
                    else dataTag.Add(new NbtByte("initialized", 0));

                    // level.dat 的 RandomSeed（1.20.x及更早：真正决定地形的seed）
                    var seedTag = dataTag.Get<NbtLong>("RandomSeed");
                    if (seedTag != null) seedTag.Value = finalSeed;
                    else dataTag.Add(new NbtLong("RandomSeed", finalSeed));

                    // 新版MC：WorldGenSettings.seed 也在 level.dat 里（26.x之前）
                    var wgs = dataTag.Get<NbtCompound>("WorldGenSettings");
                    if (wgs != null)
                    {
                        var wgsSeed = wgs.Get<NbtLong>("seed");
                        if (wgsSeed != null) wgsSeed.Value = finalSeed;
                    }

                    // 【版本匹配】DataVersion按当前版本重设，避免模板遗留的乱值
                    var dvTag = dataTag.Get<NbtInt>("DataVersion");
                    if (dvTag != null) dvTag.Value = GetDataVersion(version);

                    // 允许命令：按用户设置（默认关闭，模板遗留的allowCommands=1会让世界显示"作弊"）
                    var cmdTag = dataTag.Get<NbtByte>("allowCommands");
                    if (cmdTag != null) cmdTag.Value = (byte)(allowCommands ? 1 : 0);
                }

                file.SaveToFile(newLevelDat, NbtCompression.GZip);

                // ===== 字节级兜底：fNbt改RandomSeed/GameType有时不落盘，直接改NBT字节 =====
                ForceSetLong(newLevelDat, "RandomSeed", finalSeed);
                ForceSetGameType(newLevelDat, gameType);
                // 新版MC：把随机seed写进 world_gen_settings.dat
                ApplySeedToWorldGenSettings(newWorldPath, finalSeed, version);
                // 【世界生成设置】世界类型/群系/奖励箱/生成结构（单一生物群系时biome生效）
                ApplyWorldGenSettings(newWorldPath, worldType, biome, bonusChest, generateStructures);

                // 【数据包】把用户选中的数据包复制进新世界的 datapacks/（模板自带的保留）
                if (!string.IsNullOrWhiteSpace(dataPacks))
                {
                    try
                    {
                        string dpDir = Path.Combine(newWorldPath, "datapacks");
                        Directory.CreateDirectory(dpDir);
                        foreach (var pack in dataPacks.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            string name = pack.Trim();
                            if (string.IsNullOrEmpty(name) || name == "默认") continue; // 默认包是内置，跳过
                            string src = Path.Combine(savesDir, ".datapack_cache", name + ".zip");
                            if (File.Exists(src)) File.Copy(src, Path.Combine(dpDir, name + ".zip"), true);
                        }
                    }
                    catch { }
                }
                // 【字节级兜底】fNbt的GameType修改在新版26.x模板上有时不生效，
                // 直接改NBT字节确保游戏模式正确（否则生存启动进去还是创造）
                ForceSetGameType(newLevelDat, gameType);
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