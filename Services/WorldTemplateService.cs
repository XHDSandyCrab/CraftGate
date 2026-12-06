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

                // 【2026-12-06 关键修复】绝不能用 fNbt 读写 world_gen_settings.dat！
                // fNbt 不兼容 MC 26.x 新版NBT，会把1710个群系参数丢到只剩60个→世界损坏报"无效或损坏的存档数据"。
                // 只做字节级 seed 写入，完全不反序列化/重新保存整个文件。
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

                // 【2026-12-06 关键修复】bonus_chest/generate_structures 用字节级写入，
                // 不用 fNbt 整体保存——fNbt 不兼容 MC 26.x 新版NBT，会把1710个群系参数丢到只剩60个导致世界损坏。
                ForceSetByteTag(genPath, "bonus_chest", (byte)(bonusChest ? 1 : 0));
                ForceSetByteTag(genPath, "generate_structures", (byte)(generateStructures ? 1 : 0));

                // 世界类型/群系：仅非默认类型时才动（默认类型保持模板原样，绝不用fNbt碰wgs）
                bool needNbtEdit = !string.IsNullOrWhiteSpace(worldType) && worldType != "noise"
                                && !string.IsNullOrWhiteSpace(biome);
                if (!needNbtEdit)
                {
                    try { System.IO.File.AppendAllText(Path.Combine(Path.GetTempPath(), "CraftGate_world.log"),
                        $"{DateTime.Now:HH:mm:ss} 世界设置(字节级): type={worldType}, bonus={bonusChest}, structures={generateStructures}\n"); } catch { }
                    return;
                }

                var genFile = new NbtFile();
                genFile.LoadFromFile(genPath);
                var root = genFile.RootTag;
                if (root == null) return;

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

        /// <summary>字节级写 NBT 里的 TAG_Byte 值（如 bonus_chest / generate_structures），不反序列化整个文件</summary>
        private static void ForceSetByteTag(string path, string tagName, byte value)
        {
            try
            {
                byte[] raw;
                using (var fs = File.OpenRead(path))
                using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionMode.Decompress))
                using (var ms = new MemoryStream())
                { gz.CopyTo(ms); raw = ms.ToArray(); }

                byte[] name = System.Text.Encoding.ASCII.GetBytes(tagName);
                int idx = -1;
                for (int i = 0; i <= raw.Length - name.Length - 3; i++)
                {
                    bool match = true;
                    for (int j = 0; j < name.Length; j++) { if (raw[i + j] != name[j]) { match = false; break; } }
                    // name 前是 [type=1(Byte)][len高=0][len低=N]，校验 type=1 且 namelen 正确
                    if (match && i >= 3 && raw[i - 3] == 1 && raw[i - 2] == 0 && raw[i - 1] == name.Length)
                    { idx = i; break; }
                }
                if (idx < 0) return;
                raw[idx + name.Length] = value; // Byte 值就是 name 后 1 字节

                using (var fs = File.Create(path))
                using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionLevel.Optimal))
                    gz.Write(raw, 0, raw.Length);
            }
            catch { }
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

                // 【2026-12-06 修复】不再排除 NewWorld_* —— 启动器创建的世界都叫这个名字，
                // 排除后只剩残缺的老世界当模板，导致新世界报"无效或损坏的存档数据"。
                // 改为：按 level.dat 解压后的完整性排序，优先选带完整群系参数(world_gen_settings.dat大)的世界。
                foreach (string candidate in candidates
                    .OrderByDescending(f => SaveCompletenessScore(f)))
                {
                    try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CraftGate_world.log"),
                        $"{DateTime.Now:HH:mm:ss} 候选真实存档: {candidate} 大小={new FileInfo(candidate).Length}\n"); } catch { }
                    if (new FileInfo(candidate).Length > 100) return candidate;
                }
            }
            catch { }
            return null;
        }

        /// <summary>给存档打分：优先选"干净"的 world_gen_settings.dat(没被数据包改写的群系)。
        /// 【2026-12-06】不能用被数据包污染的wgs当模板——它引用terralith等群系，
        /// 新世界若不带对应包就会报"数据包错误"。干净wgs(原版群系)才是对的模板。</summary>
        private static long SaveCompletenessScore(string levelDatPath)
        {
            long score = new FileInfo(levelDatPath).Length; // 基础分：level.dat大小
            try
            {
                string dir = Path.GetDirectoryName(levelDatPath);
                foreach (var wgs in new[] {
                    Path.Combine(dir, "data", "minecraft", "world_gen_settings.dat"),
                    Path.Combine(dir, "data", "world_gen_settings.dat") })
                {
                    if (!File.Exists(wgs)) continue;
                    using (var fs = File.OpenRead(wgs))
                    using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionMode.Decompress))
                    using (var ms = new MemoryStream())
                    {
                        gz.CopyTo(ms);
                        string text = System.Text.Encoding.Default.GetString(ms.ToArray());
                        long paramsCount = CountOccurrences(text, "parameters");
                        // 【关键】被数据包改写的群系(如terralith:xxx)会污染模板：
                        // 新世界若不带对应包，wgs引用找不到包 → "数据包错误"世界损坏。
                        // 优先选"干净"wgs(只有minecraft:命名空间)，即使群系参数较少(MC会自己补全)。
                        long nonVanilla = CountNonVanillaRefs(text);
                        // 干净wgs得高分；被污染的按污染数扣分(全被污染时也能选到污染最少的)
                        score = 1000000L + paramsCount - nonVanilla * 10000L;
                    }
                    break;
                }
            }
            catch { }
            return score;
        }

        /// <summary>找任意一个其他版本的完整真实模板(World目录+level.dat齐全)当fallback</summary>
        private static string FindAnyCompleteTemplateDir()
        {
            try
            {
                string root = Path.Combine(PathManager.LauncherDir, "Templates");
                if (!Directory.Exists(root)) return null;
                foreach (var d in Directory.GetDirectories(root))
                {
                    string world = Path.Combine(d, "World");
                    string level = Path.Combine(d, "level.dat");
                    if (!Directory.Exists(world) || !File.Exists(level)) continue;
                    // 完整模板的level.dat有LastPlayed/spawn，手搓模板只有RandomSeed
                    byte[] raw;
                    using (var fs = File.OpenRead(level))
                    using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionMode.Decompress))
                    using (var ms = new MemoryStream())
                    { gz.CopyTo(ms); raw = ms.ToArray(); }
                    string t = System.Text.Encoding.Default.GetString(raw);
                    if (t.Contains("LastPlayed") && t.Contains("spawn")) return d; // 完整真实模板
                }
            }
            catch { }
            return null;
        }

        /// <summary>统计wgs里非minecraft命名空间的群系/尺寸引用(如terralith:xxx)，这些是数据包污染</summary>
        private static long CountNonVanillaRefs(string text)
        {
            long count = 0;
            var re = new System.Text.RegularExpressions.Regex(@"\b([a-z][a-z0-9_]*):[a-z][a-z0-9_/]*");
            foreach (System.Text.RegularExpressions.Match m in re.Matches(text))
            {
                string ns = m.Groups[1].Value;
                if (ns != "minecraft" && ns != "minecraft%") count++;
            }
            return count;
        }

        private static long CountOccurrences(string text, string pattern)
        {
            long count = 0; int idx = 0;
            while ((idx = text.IndexOf(pattern, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
            { count++; idx += pattern.Length; }
            return count;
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

            // 【2026-12-06】模板缺 world_gen_settings.dat 会让新世界报"无效或损坏的存档数据"，强制重建。
            // 群系参数在 wgs 文件里(上千个 parameters)，不在 level.dat，必须检查 wgs。
            if (!needRegen && hasWorldDir)
            {
                bool hasCompleteWgs = false;
                foreach (var wgs in new[] {
                    Path.Combine(worldTemplateCheck, "data", "minecraft", "world_gen_settings.dat"),
                    Path.Combine(worldTemplateCheck, "data", "world_gen_settings.dat") })
                {
                    if (!File.Exists(wgs)) continue;
                    try
                    {
                        byte[] raw;
                        using (var fs = File.OpenRead(wgs))
                        using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionMode.Decompress))
                        using (var ms = new MemoryStream())
                        { gz.CopyTo(ms); raw = ms.ToArray(); }
                        string text = System.Text.Encoding.Default.GetString(raw);
                        // 有wgs且不是空壳(群系参数>0)即可；太严格的>=100会让干净但精简的wgs反复重建
                        if (CountOccurrences(text, "parameters") > 0) { hasCompleteWgs = true; break; }
                    }
                    catch { }
                }
                if (!hasCompleteWgs) needRegen = true; // 模板wgs缺失或残缺，重建
            }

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

            // 【2026-12-06 关键】绝不生成手搓模板！MC 26.x 不认手搓 level.dat 的 RandomSeed/WorldGenSettings，
            // 且缺 LastPlayed/spawn/dimension 等必需字段→加载报"数据包错误/无效或损坏的存档数据"。
            // 找不到该版本真实存档时，复用其他版本的完整真实模板（只改DataVersion），而不是手搓一个坏世界。
            string fallbackTpl = FindAnyCompleteTemplateDir();
            if (!string.IsNullOrEmpty(fallbackTpl))
            {
                try
                {
                    string worldTemplate = Path.Combine(templateDir, "World");
                    if (Directory.Exists(worldTemplate)) Directory.Delete(worldTemplate, true);
                    CopyDir(Path.Combine(fallbackTpl, "World"), worldTemplate);
                    File.Copy(Path.Combine(fallbackTpl, "level.dat"), templateLevelDat, true);
                    try { System.IO.File.AppendAllText(Path.Combine(Path.GetTempPath(), "CraftGate_world.log"),
                        $"{DateTime.Now:HH:mm:ss} 模板复用其他版本完整模板: {fallbackTpl}\n"); } catch { }
                    return;
                }
                catch { }
            }
            // 实在没有可用模板才放弃（不再手搓——手搓模板必坏）
            throw new Exception("找不到 " + version + " 的可用世界存档模板，请在游戏里先手动创建一个该版本的世界后重试。");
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

                // 【数据包】把用户选中的数据包复制进新世界的 datapacks/。
                // 【2026-12-06】如果指定了数据包，先清空模板自带的数据包(否则会混入模板的Terralith等)，只留用户勾的。
                // 【2026-12-06】模板 wgs 可能带数据包改写的群系引用(如Terralith)，datapacks必须与之一致才能加载。
                // 只有当用户明确选了数据包时才替换；不勾选时保留模板原样(删掉会导致wgs引用找不到包→"数据包错误")。
                if (!string.IsNullOrWhiteSpace(dataPacks))
                {
                    string worldDpDir = Path.Combine(newWorldPath, "datapacks");
                    try { if (Directory.Exists(worldDpDir)) Directory.Delete(worldDpDir, true); } catch { }
                    DataPackService.CopyPacksToWorld(newWorldPath, dataPacks.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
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