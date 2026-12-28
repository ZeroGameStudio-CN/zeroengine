using System;
using UnityEngine;

namespace ZeroEngine.UI
{
    /// <summary>与输入设备和具体任务分离的对话焦点、显隐和头像布局。</summary>
    public sealed class ConversationPresenter
    {
        public int Count { get; private set; }
        public int Selected { get; private set; } = -1;
        public string Key { get; private set; }
        public int Speaker { get; private set; } = -1;
        public float Progress { get; private set; }
        public float Alpha => Progress * Progress * (3f - 2f * Progress);
        public bool Visible => Key != null;
        public bool CanPick => Visible && Count > 0 && Progress >= .36f;

        public bool Bind(int speaker, string key, int count)
        {
            if (speaker < 0 || count < 0) throw new ArgumentOutOfRangeException();
            if (string.IsNullOrEmpty(key)) throw new ArgumentException(nameof(key));
            if (speaker == Speaker && key == Key && count == Count) return false;
            Speaker = speaker;
            Key = key;
            Count = count;
            Selected = count == 0 ? -1 : 0;
            return true;
        }

        public void Close()
        {
            Key = null;
            Speaker = Selected = -1;
            Count = 0;
        }

        public void Advance(float deltaTime)
        {
            if (!float.IsFinite(deltaTime) || deltaTime < 0) throw new ArgumentOutOfRangeException(nameof(deltaTime));
            Progress = Mathf.MoveTowards(Progress, Visible ? 1f : 0f, deltaTime / (Visible ? .216f : .143f));
        }

        public bool Select(int option)
        {
            if (!CanPick || option < 0 || option >= Count) return false;
            Selected = option;
            return true;
        }

        public bool Move(int direction)
        {
            if (!CanPick || direction == 0) return false;
            int value = Selected + Math.Sign(direction);
            Selected = value < 0 ? Count - 1 : value == Count ? 0 : value;
            return true;
        }

        public int Confirm() => CanPick ? Selected : -1;

        // 图集从左上角编号。内缩来自每格的像素比例，防止采样到邻页。
        public static Rect Portrait(int id, int columns, int rows, float inset = .012f)
        {
            if (columns < 1 || rows < 1 || id < 0 || id / columns >= rows)
                throw new ArgumentOutOfRangeException(nameof(id));
            if (!float.IsFinite(inset) || inset < 0 || inset >= .5f)
                throw new ArgumentOutOfRangeException(nameof(inset));
            return new Rect((id % columns + inset) / columns, (rows - 1 - id / columns + inset) / rows,
                (1f - 2f * inset) / columns, (1f - 2f * inset) / rows);
        }
    }
}
