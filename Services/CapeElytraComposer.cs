using System;
using System.IO;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace CraftGate.Services
{
    /// <summary>
    /// 披风 + 鞘翅图集合成：Minecraft 的披风和鞘翅共用一张 64x32 纹理，
    /// 披风占左侧(x 0-21, y 0-16)，鞘翅占右侧(x 22-45, y 0-21)。
    /// 用户分别选了披风款式和鞘翅款式后，用 ImageSharp 把两块区域合成到一张 64x32 图，
    /// 供 CustomSkinLoader 的 cape/elytra 引用使用。
    /// </summary>
    public static class CapeElytraComposer
    {
        // 图集中各部分的区域（64x32 画布）
        private static readonly Rectangle CapeArea = new Rectangle(0, 0, 22, 17);   // 披风 x0-21 y0-16
        private static readonly Rectangle ElytraArea = new Rectangle(22, 0, 24, 22); // 鞘翅 x22-45 y0-21

        /// <summary>
        /// 检测图里鞘翅UV区(x22-45,y0-21)有没有非透明像素。
        /// skinmc 有些"鞘翅"其实是披风图，UV区空白→渲染时只有人物没翅膀，需过滤掉。
        /// </summary>
        public static bool HasElytraPixels(string imagePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath)) return false;
                using (var img = Image.Load<Rgba32>(imagePath))
                {
                    int w = img.Width, h = img.Height;
                    double sx = w / 64.0, sy = h / 32.0;
                    for (int y = 0; y < 22; y++)
                    {
                        int py = Math.Min((int)(y * sy), h - 1);
                        for (int x = 22; x < 46; x++)
                        {
                            int px = Math.Min((int)(x * sx), w - 1);
                            var c = img[px, py];
                            // 非透明且不是纯黑（纯黑多半是透明区残留）
                            if (c.A > 20 && (c.R + c.G + c.B) > 30) return true;
                        }
                    }
                    return false;
                }
            }
            catch { return false; }
        }

        /// <summary>
        /// 合成披风+鞘翅到一张 64x32 PNG。
        /// </summary>
        /// <param name="capePath">披风原图路径(64x32)，可为 null/空表示只用鞘翅</param>
        /// <param name="elytraPath">鞘翅原图路径(64x32)，可为 null/空表示只用披风</param>
        /// <param name="outputPath">输出 PNG 路径</param>
        /// <returns>是否成功</returns>
        public static bool Compose(string capePath, string elytraPath, string outputPath)
        {
            if (string.IsNullOrWhiteSpace(capePath) && string.IsNullOrWhiteSpace(elytraPath))
                return false;

            try
            {
                // 64x32 全透明画布（Rgba32 适合 MC 纹理）
                using (var canvas = new Image<Rgba32>(64, 32, new Rgba32(0, 0, 0, 0)))
                {
                    // ImageSharp 2.x：用 Mutate + DrawImage 把源图指定区域画到画布指定位置
                    // 先复制披风区域
                    if (!string.IsNullOrWhiteSpace(capePath) && File.Exists(capePath))
                        BlitRegion(canvas, capePath, CapeArea);

                    // 再复制鞘翅区域
                    if (!string.IsNullOrWhiteSpace(elytraPath) && File.Exists(elytraPath))
                        BlitRegion(canvas, elytraPath, ElytraArea);

                    Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? ".");
                    canvas.Save(outputPath);
                }
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("披风/鞘翅图集合成失败: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 用 ImageSharp 把鞘翅原图最近邻放大到高清图(8倍=512x256)，供 3D 预览稳定清晰显示。
        /// 这样 3D 端拿到的是本地生成的高清图，UV 采样更精确。
        /// </summary>
        public static string MakeElytraPreview(string srcPath, string outputPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(srcPath) || !File.Exists(srcPath)) return null;
                using (var src = Image.Load<Rgba32>(srcPath))
                using (var big = new Image<Rgba32>(src.Width * 8, src.Height * 8))
                {
                    for (int y = 0; y < src.Height; y++)
                        for (int x = 0; x < src.Width; x++)
                        {
                            var px = src[x, y];
                            for (int dy = 0; dy < 8; dy++)
                                for (int dx = 0; dx < 8; dx++)
                                    big[x * 8 + dx, y * 8 + dy] = px;
                        }
                    Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? ".");
                    big.Save(outputPath);
                    return outputPath;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("鞘翅预览图生成失败: " + ex.Message);
                return null;
            }
        }

        /// <summary>把源图的指定矩形区域逐像素复制到目标画布对应位置（不依赖 Drawing 包）。</summary>
        private static void BlitRegion(Image<Rgba32> canvas, string srcPath, Rectangle region)
        {
            using (var src = Image.Load<Rgba32>(srcPath))
            {
                // 源图可大可小：按 64x32 归一化坐标缩放采样（用户上传高清图也能用）
                int sw = src.Width, sh = src.Height;
                if (sw <= 0 || sh <= 0) return;
                double sx = sw / 64.0, sy = sh / 32.0;

                for (int y = region.Y; y < region.Y + region.Height && y < 32; y++)
                {
                    for (int x = region.X; x < region.X + region.Width && x < 64; x++)
                    {
                        int srcX = Math.Min(sw - 1, (int)(x * sx));
                        int srcY = Math.Min(sh - 1, (int)(y * sy));
                        canvas[x, y] = src[srcX, srcY];
                    }
                }
            }
        }
    }
}
