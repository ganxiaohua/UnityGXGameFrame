using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace GameFrame.Runtime
{
    /// <summary>
    /// 按连续 ID 去重的稀疏集。删除时由末项补位，逆序遍历期间可删除当前项。
    /// </summary>
    public class IndexHashSet<T> : IEnumerable<T>, IEnumerable where T : IContinuousID
    {
        // positions[id] 记录 Datas 下标加一，0 表示该 ID 不在集合中。
        private int[] positions;

        /// <summary>仅供读取。通过集合的 Add、Remove 和 Clear 修改成员，以保持反向索引同步。</summary>
        public List<T> Datas { get; private set; }

        public int Count => Datas.Count;

        public IndexHashSet(int capacity)
        {
            Datas = new List<T>(capacity);
            positions = new int[capacity == 0 ? 4 : capacity];
        }

        public void SetCapacity(int capacity)
        {
            Datas.Capacity = capacity;
            if (capacity > positions.Length)
                Array.Resize(ref positions, capacity);
        }

        public bool Add(T data)
        {
            int id = data.ID;
            if (id >= positions.Length)
                Array.Resize(ref positions, Math.Max(positions.Length * 2, id + 1));
            if (positions[id] != 0) return false;

            Datas.Add(data);
            positions[id] = Datas.Count;
            return true;
        }

        public bool Remove(T data)
        {
            int id = data.ID;
            if ((uint)id >= (uint)positions.Length) return false;
            int index = positions[id] - 1;
            // ID 会复用，旧实体不能移除相同 ID 的新代次。
            if (index < 0 || !EqualityComparer<T>.Default.Equals(Datas[index], data))
                return false;

            Datas.RemoveAtSwapBack(index);
            if (index < Datas.Count)
                positions[Datas[index].ID] = index + 1;
            positions[id] = 0;
            return true;
        }

        public void Clear()
        {
            foreach (var data in Datas)
                positions[data.ID] = 0;
            Datas.Clear();
        }

        public Enumerator GetEnumerator() => new Enumerator(Datas);

        IEnumerator<T> IEnumerable<T>.GetEnumerator() => this.Datas.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }


        [StructLayout(LayoutKind.Auto)]
        public struct Enumerator : IEnumerator<T>, IEnumerator
        {
            private List<T> Item;
            private int cur;

            internal Enumerator(List<T> item)
            {
                Item = item;
                cur = item.Count;
            }

            public T Current
            {
                get { return Item[cur]; }
            }

            object IEnumerator.Current => Current;

            public void Dispose()
            {
                cur = Item.Count;
            }

            public bool MoveNext()
            {
                return --cur >= 0;
            }

            void IEnumerator.Reset()
            {
                cur = Item.Count;
            }
        }
    }
}
