using System;
using System.Collections.Generic;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation.Editor
{
    public readonly struct AsepriteFrameRect
    {
        public string Name { get; }
        public int X { get; }
        public int Y { get; }
        public int Width { get; }
        public int Height { get; }
        public int DurationMs { get; }

        public AsepriteFrameRect(string name, int x, int y, int width, int height, int durationMs)
        {
            Name = name ?? string.Empty;
            X = x;
            Y = y;
            Width = width;
            Height = height;
            DurationMs = durationMs;
        }
    }

    public readonly struct AsepriteTagRange
    {
        public string Name { get; }
        public int FromFrame { get; }
        public int ToFrame { get; }
        public string Direction { get; }

        public AsepriteTagRange(string name, int fromFrame, int toFrame, string direction)
        {
            Name = name ?? string.Empty;
            FromFrame = fromFrame;
            ToFrame = toFrame;
            Direction = direction ?? "forward";
        }
    }

    public sealed class AsepriteGeometrySummary
    {
        public int ImageWidth { get; }
        public int ImageHeight { get; }
        public IReadOnlyList<AsepriteFrameRect> Frames { get; }
        public IReadOnlyList<AsepriteTagRange> Tags { get; }

        public AsepriteGeometrySummary(int imageWidth, int imageHeight, List<AsepriteFrameRect> frames, List<AsepriteTagRange> tags)
        {
            ImageWidth = imageWidth;
            ImageHeight = imageHeight;
            Frames = frames ?? new List<AsepriteFrameRect>();
            Tags = tags ?? new List<AsepriteTagRange>();
        }
    }

    /// <summary>
    /// 零外部 DLL 依赖的 Aseprite 导出 JSON 解析器（同时支持 Hash 与 Array 两种格式）。
    /// 仅用于读取上游图集几何与标签元信息，绝不覆盖 .animlib 中的玩法事件/挂点/判定窗。
    /// </summary>
    public static class AnimLibAsepriteGeometryParser
    {
        public static bool TryParse(string jsonText, out AsepriteGeometrySummary summary, out string error)
        {
            summary = null;
            if (!AnimLibraryJsonParser.TryParseRawJson(jsonText, out object rawRoot, out string parseError))
            {
                error = parseError;
                return false;
            }

            if (!(rawRoot is Dictionary<string, object> root))
            {
                error = "Aseprite JSON 根节点必须是对象。";
                return false;
            }

            var frames = new List<AsepriteFrameRect>();
            if (root.TryGetValue("frames", out object framesRaw))
            {
                if (framesRaw is Dictionary<string, object> framesMap)
                {
                    foreach (KeyValuePair<string, object> kv in framesMap)
                    {
                        if (kv.Value is Dictionary<string, object> fObj)
                        {
                            frames.Add(ReadFrame(kv.Key, fObj));
                        }
                    }
                }
                else if (framesRaw is List<object> framesList)
                {
                    for (int i = 0; i < framesList.Count; i++)
                    {
                        if (framesList[i] is Dictionary<string, object> fObj)
                        {
                            string name = ReadString(fObj, "filename", i.ToString());
                            frames.Add(ReadFrame(name, fObj));
                        }
                    }
                }
            }

            int imageWidth = 0;
            int imageHeight = 0;
            var tags = new List<AsepriteTagRange>();
            if (root.TryGetValue("meta", out object metaRaw) && metaRaw is Dictionary<string, object> meta)
            {
                if (meta.TryGetValue("size", out object sizeRaw) && sizeRaw is Dictionary<string, object> size)
                {
                    imageWidth = ReadInt(size, "w", 0);
                    imageHeight = ReadInt(size, "h", 0);
                }

                if (meta.TryGetValue("frameTags", out object tagsRaw) && tagsRaw is List<object> tagList)
                {
                    for (int i = 0; i < tagList.Count; i++)
                    {
                        if (tagList[i] is Dictionary<string, object> tObj)
                        {
                            tags.Add(new AsepriteTagRange(
                                ReadString(tObj, "name", string.Empty),
                                ReadInt(tObj, "from", 0),
                                ReadInt(tObj, "to", 0),
                                ReadString(tObj, "direction", "forward")));
                        }
                    }
                }
            }

            if (frames.Count == 0)
            {
                error = "Aseprite JSON 缺少有效的 frames 列表。";
                return false;
            }

            summary = new AsepriteGeometrySummary(imageWidth, imageHeight, frames, tags);
            error = null;
            return true;
        }

        private static AsepriteFrameRect ReadFrame(string name, Dictionary<string, object> obj)
        {
            int x = 0, y = 0, w = 0, h = 0;
            if (obj.TryGetValue("frame", out object rectRaw) && rectRaw is Dictionary<string, object> rect)
            {
                x = ReadInt(rect, "x", 0);
                y = ReadInt(rect, "y", 0);
                w = ReadInt(rect, "w", 0);
                h = ReadInt(rect, "h", 0);
            }

            int duration = ReadInt(obj, "duration", 100);
            return new AsepriteFrameRect(name, x, y, w, h, duration);
        }

        private static int ReadInt(Dictionary<string, object> obj, string key, int fallback)
        {
            if (obj.TryGetValue(key, out object val) && val is double d)
            {
                return (int)Math.Round(d);
            }

            return fallback;
        }

        private static string ReadString(Dictionary<string, object> obj, string key, string fallback)
        {
            if (obj.TryGetValue(key, out object val) && val is string s)
            {
                return s;
            }

            return fallback;
        }
    }
}
