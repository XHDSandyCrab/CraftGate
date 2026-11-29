using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace CraftGate.Services
{
    /// <summary>
    /// 崩溃错误知识库：内置常见崩溃模式 + 识别方式 + 修复策略。
    /// 自动修复从日志里逐条匹配规则，而不是到处写死正则。
    /// 新增错误类型 = 在 Rules 里加一条即可。
    /// </summary>
    public static class CrashKnowledgeBase
    {
        public class Rule
        {
            public string Key { get; set; }          // 规则标识
            public string Name { get; set; }         // 中文名
            public string Pattern { get; set; }      // 识别正则
            public string FixKind { get; set; }      // remove / install / library / ignore
            public string FixTarget { get; set; }    // 要移除/安装的 mod id 或库名
            public string Advice { get; set; }       // 修复说明/给用户的建议
            public bool RegexMultiline { get; set; }
        }

        public static readonly List<Rule> Rules = new List<Rule>
        {
            // ===== 缺失Java库（mod需要但MC本体不下载）=====
            new Rule {
                Key="missing_guava", Name="缺失Guava库",
                Pattern=@"NoClassDefFoundError:\s*com/google/common/collect/(Lists|ImmutableList)",
                FixKind="library", FixTarget="guava",
                Advice="模组需要Guava但游戏没带；启动器会自动补下缺失库到classpath"
            },
            new Rule {
                Key="missing_log4j", Name="缺失Log4j库",
                Pattern=@"NoClassDefFoundError:\s*org/apache/logging/log4j/LogManager",
                FixKind="library", FixTarget="log4j-api",
                Advice="模组需要Log4j但加载阶段未就绪；多为CSL 15.1 bootstrap bug，建议用旧版CSL"
            },

            // ===== Mixin 注入失败（mod与游戏版本不兼容）=====
            new Rule {
                Key="mixin_injection", Name="Mixin注入失败",
                Pattern=@"from\s+mod\s+([a-z0-9_\-]+)\s+failed\s+injection",
                FixKind="remove", FixTarget="$1",
                Advice="该模组与本游戏版本不兼容，移除后游戏可正常启动"
            },
            new Rule {
                Key="mixin_transform", Name="Mixin转换失败",
                Pattern=@"Mixin transformation of .*? failed[\s\S]{0,800}?from mod ([a-z0-9_\-]+)",
                FixKind="remove", FixTarget="$1",
                Advice="模组mixin转换失败，移除该模组"
            },

            // ===== Mod加载阶段崩溃（entrypoint）=====
            new Rule {
                Key="entrypoint_crash", Name="模组入口崩溃",
                Pattern=@"Could not execute entrypoint stage .*? provided by '([a-z0-9_\-]+)'",
                FixKind="remove", FixTarget="$1",
                Advice="模组在启动阶段崩溃，移除该模组"
            },

            // ===== jar文件损坏（下载不完整）=====
            // "Error analyzing [...mods\Axiom-6.1.5-for-MC1.21.4.jar]: zip END header not found"
            new Rule {
                Key="corrupt_jar", Name="模组文件损坏",
                Pattern=@"Error analyzing \[([^\]]+\.jar)\][^\n]*?zip END header not found|([A-Za-z0-9_\-\.]+\.jar)[^\n]*?zip END header not found",
                FixKind="redownload", FixTarget="$1$2",
                Advice="jar文件下载不完整(zip损坏)，自动从Modrinth重新下载覆盖"
            },

            // ===== 模组自带数据包格式错误（注册表加载失败）=====
            // "Failed to parse minecraft:worldgen/biome/swamp.json from pack mr_epicterrain"
            new Rule {
                Key="bad_pack_data", Name="模组数据包格式错误",
                Pattern=@"Failed to parse [^\n]*? from pack ([a-z0-9_\-]+)",
                FixKind="replace", FixTarget="$1",
                Advice="该模组自带的数据包JSON与当前游戏版本不兼容；自动从Modrinth下载匹配当前版本的新版替换（找不到才移除）"
            },
            new Rule {
                Key="registry_unbound", Name="注册表加载失败",
                Pattern=@"Unbound values in registry ResourceKey\[[^\]]*?/([a-z0-9_\-]+)\]",
                FixKind="ignore", FixTarget="",
                Advice="注册表有未绑定值，通常由某个模组的数据包格式错误引起"
            },

            // ===== 不兼容模组版本 =====
            new Rule {
                Key="incompatible_mod", Name="不兼容模组版本",
                Pattern=@"(?:Mod|模组)\s*'[^']+'\s*\(([a-z0-9_\-]+)\)\s*[\d\.]+[^\n]*?(?:requires|需要)\s*'?(?:minecraft|Minecraft)'?[^\d\n]*([\d\.]+)",
                FixKind="replace", FixTarget="$1",
                Advice="模组版本与游戏不匹配，替换为兼容版本"
            },

            // ===== 缺依赖（Fabric Fix行）=====
            new Rule {
                Key="fabric_fix_add", Name="Fabric依赖缺失",
                Pattern=@"add:([a-z0-9_\-]+)\s+([\d\.]+)",
                FixKind="install", FixTarget="$1",
                Advice="Fabric检测到缺失依赖，自动下载匹配版本"
            },

            // ===== 世界存档损坏 =====
            new Rule {
                Key="unknown_data_version", Name="存档数据版本错误",
                Pattern=@"Unknown data version",
                FixKind="ignore", FixTarget="",
                Advice="世界模板DataVersion缺失；CraftGate已在模板中写入正确DataVersion"
            },
            new Rule {
                Key="corrupt_save", Name="存档损坏",
                Pattern=@"invalid or corrupt|损坏的存档",
                FixKind="ignore", FixTarget="",
                Advice="世界缺附属文件(world_gen_settings.dat等)；CraftGate已改为复制完整世界模板"
            },
        };

        /// <summary>从日志中匹配知识库规则，返回命中的规则与提取到的目标(mod id等)</summary>
        public static List<MatchResult> Match(string logText)
        {
            var results = new List<MatchResult>();
            if (string.IsNullOrEmpty(logText)) return results;
            foreach (var rule in Rules)
            {
                var options = RegexOptions.IgnoreCase | (rule.RegexMultiline ? RegexOptions.Multiline : 0);
                foreach (Match m in Regex.Matches(logText, rule.Pattern, options))
                {
                    string target = rule.FixTarget;
                    // $1 $2 替换为捕获组
                    for (int g = 1; g < m.Groups.Count; g++)
                        target = target.Replace("$" + g, m.Groups[g].Value);
                    if (!results.Exists(r => r.Rule.Key == rule.Key && r.Target == target))
                        results.Add(new MatchResult { Rule = rule, Target = target, MatchedText = m.Value });
                }
            }
            return results;
        }

        public class MatchResult
        {
            public Rule Rule { get; set; }
            public string Target { get; set; }
            public string MatchedText { get; set; }
        }
    }
}
