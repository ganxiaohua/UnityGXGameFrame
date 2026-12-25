using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using GameFrame.Runtime;
using UnityEditor;

namespace GameFrame.Editor
{
    public partial class AutoCreate
    {
        private static string CapabilityPath => $"{EditorString.GetPath("CompOutPutPath")}AllCapabilitys.cs";

        public static void AutoBindingCapabilityScript()
        {
            if (EditorApplication.isPlaying) return;
            LoadText();
            CreateCapabiltys(ReadCapabilityOrder());
            AssetDatabase.Refresh();
            Debugger.Log("生成完毕");
        }

        // Preserve the order of systems with the same tick priority across regeneration.
        private static Dictionary<string, int> ReadCapabilityOrder()
        {
            var order = new Dictionary<string, int>();
            if (File.Exists(CapabilityPath))
                foreach (Match m in Regex.Matches(File.ReadAllText(CapabilityPath), @"RegisterCapability<([\w.]+)>"))
                    order[m.Groups[1].Value] = order.Count;
            return order;
        }

        private static void CreateCapabiltys(Dictionary<string, int> order)
        {
            var assemblies = new HashSet<string>(EditorString.GetPaths("AssemblyNames"));
            var systems = new List<CapabilitySystem>();
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (!assemblies.Contains(assembly.GetName().Name)) continue;
                foreach (var type in assembly.GetTypes())
                    if (!type.IsAbstract && !type.ContainsGenericParameters && typeof(CapabilitySystem).IsAssignableFrom(type))
                        systems.Add((CapabilitySystem)Activator.CreateInstance(type));
            }

            int Previous(Type type) => order.TryGetValue(type.FullName, out int index) ? index : int.MaxValue;
            systems.Sort((left, right) =>
            {
                int comparison = left.TickGroupOrder.CompareTo(right.TickGroupOrder);
                if (comparison != 0) return comparison;
                comparison = Previous(left.GetType()).CompareTo(Previous(right.GetType()));
                return comparison != 0 ? comparison : string.CompareOrdinal(left.GetType().FullName, right.GetType().FullName);
            });

            string template = sTextDictionary[CreateAuto.Capability];
            string newline = template.Contains("\r\n") ? "\r\n" : "\n";
            sTempStr.Clear();
            foreach (var system in systems)
                sTempStr.Append($"        world.RegisterCapability<{system.GetType().FullName}>();").Append(newline);
            File.WriteAllText(CapabilityPath, string.Format(template, systems.Count, sTempStr));
        }
    }
}
