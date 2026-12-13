using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using CraftGate.Services;

namespace CraftGate.Core.Game
{
    /// <summary>
    /// 【2026-12-12】自包含版本 JSON 生成器：安装加载器时就把原版 JSON 的内容完整合并进去，
    /// 生成一个"不写 inheritsFrom"的独立版本 JSON。
    /// 目的：彻底弃用父模板(inheritsFrom)机制，让每个版本自给自足——取消版本隔离后，
    /// 版本 JSON 不依赖父版本目录也能启动。
    ///
    /// 注意：原版 client.jar 是共享文件，通过 JSON 的 "jar" 字段指向原版版本号，
    /// GameLauncher 会去 versions/{jar}/{jar}.jar 取；这不是 inheritsFrom，只是 jar 来源标记。
    /// </summary>
    public static class SelfContainedJsonBuilder
    {
        /// <summary>
        /// 构建自包含版本 JSON。
        /// </summary>
        /// <param name="newVersionId">新版本ID（如 1.21.4-fabric-0.16.9）</param>
        /// <param name="mcVersion">原版MC版本（如 1.21.4）</param>
        /// <param name="loaderProfile">加载器 profile JSON（Fabric/Quilt 官方直接给；Forge/NeoForge 从 installer 解出）</param>
        /// <param name="forceJarFrom">兼容旧参数（现已忽略：jar 始终复制进新版本目录并指向自己）</param>
        /// <returns>写好的版本 JSON 路径</returns>
        public static string Build(string newVersionId, string mcVersion, JObject loaderProfile, string forceJarFrom = null)
        {
            if (loaderProfile == null) throw new ArgumentNullException(nameof(loaderProfile));

            // 1. 读原版 JSON 作为基底
            string vanillaJsonPath = Path.Combine(PathManager.GetVersionDir(mcVersion), mcVersion + ".json");
            if (!File.Exists(vanillaJsonPath))
                throw new FileNotFoundException($"构建自包含版本失败：找不到原版 JSON {vanillaJsonPath}");
            JObject vanilla = JObject.Parse(File.ReadAllText(vanillaJsonPath));

            // 2. 以原版为基底，加载器 profile 覆盖（复用既有合并算法）
            JObject merged = (JObject)vanilla.DeepClone();

            // 标识类：加载器优先，id 强制用新版本ID
            merged["id"] = newVersionId;
            CopyIfPresent(loaderProfile, merged, "mainClass");
            CopyIfPresent(loaderProfile, merged, "type");
            CopyIfPresent(loaderProfile, merged, "releaseTime");
            CopyIfPresent(loaderProfile, merged, "time");
            CopyIfPresent(loaderProfile, merged, "javaVersion");
            CopyIfPresent(loaderProfile, merged, "assetIndex");
            CopyIfPresent(loaderProfile, merged, "assets");
            CopyIfPresent(loaderProfile, merged, "logging");

            // 3. libraries 合并去重（加载器覆盖原版同名库）
            JArray mergedLibs = VersionJsonHelper.MergeLibraries(
                vanilla["libraries"] as JArray, loaderProfile["libraries"] as JArray);
            if (mergedLibs != null) merged["libraries"] = mergedLibs;

            // 4. arguments 合并（game/jvm 数组拼接）
            MergeArguments(vanilla, loaderProfile, merged);

            // 老版本 minecraftArguments：加载器有就用加载器的
            if (loaderProfile["minecraftArguments"] != null)
                merged["minecraftArguments"] = loaderProfile["minecraftArguments"];

            // 5. downloads.client：加载器魔改过客户端(如OptiFine)就用加载器的，否则保留原版
            if (loaderProfile["downloads"]?["client"] != null)
            {
                if (merged["downloads"] == null) merged["downloads"] = new JObject();
                merged["downloads"]["client"] = loaderProfile["downloads"]["client"];
            }

            // 6. 【2026-12-13 彻底自包含】把原版 client.jar 复制进加载器版本自己的目录，
            //    jar 字段指向自己(newVersionId)，不再依赖 versions/{mcVersion}/ 父版本目录。
            //    GameLauncher 会用 jar 字段定位 jar，指向自己即可完全独立。
            string versionDir = PathManager.GetVersionDir(newVersionId);
            Directory.CreateDirectory(versionDir);
            string ownJar = Path.Combine(versionDir, newVersionId + ".jar");
            // 若 processor 已生成魔改 client.jar（Forge/NeoForge/OptiFine），不覆盖
            if (!File.Exists(ownJar))
            {
                string vanillaJar = Path.Combine(PathManager.GetVersionDir(mcVersion), mcVersion + ".jar");
                if (File.Exists(vanillaJar))
                {
                    try { File.Copy(vanillaJar, ownJar, true); }
                    catch { }
                }
            }
            merged["jar"] = newVersionId; // 指向自己，彻底不依赖父版本

            // 7. 彻底移除继承字段——不留任何父模板残留
            merged.Remove("inheritsFrom");
            merged.Remove("patches");

            // 8. 落盘
            string outPath = Path.Combine(versionDir, newVersionId + ".json");
            File.WriteAllText(outPath, merged.ToString(Newtonsoft.Json.Formatting.Indented));
            return outPath;
        }

        private static void CopyIfPresent(JObject src, JObject dst, string key)
        {
            if (src[key] != null) dst[key] = src[key].DeepClone();
        }

        private static void MergeArguments(JObject vanilla, JObject loader, JObject merged)
        {
            JObject vArgs = vanilla["arguments"] as JObject;
            JObject lArgs = loader["arguments"] as JObject;
            if (vArgs == null && lArgs == null) return;

            JObject result = new JObject();
            foreach (string key in new[] { "game", "jvm" })
            {
                JArray vArr = vArgs?[key] as JArray;
                JArray lArr = lArgs?[key] as JArray;
                if (vArr == null && lArr == null) continue;
                JArray arr = new JArray();
                if (vArr != null) foreach (var t in vArr) arr.Add(t.DeepClone());
                if (lArr != null) foreach (var t in lArr) arr.Add(t.DeepClone());
                result[key] = arr;
            }
            merged["arguments"] = result;
        }
    }
}
