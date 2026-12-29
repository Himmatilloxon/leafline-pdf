using System;
using System.Collections.Generic;
using System.Linq;

namespace Leafline.App
{
    /// <summary>Finds the feature modules of this assembly. A type implementing several contracts gets one shared instance.</summary>
    internal static class Features
    {
        public static readonly List<IFeatureModule> Modules = new List<IFeatureModule>();
        public static readonly List<IContextMenuProvider> ContextMenus = new List<IContextMenuProvider>();
        public static readonly List<ISidePane> SidePanes = new List<ISidePane>();
        static readonly Type defaultTool;

        static Features()
        {
            Type[] types;
            try { types = typeof(Features).Assembly.GetTypes(); } catch (System.Reflection.ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
            foreach (var t in types)
            {
                if (!t.IsPublic || t.IsAbstract || !t.IsClass) continue;
                bool module = typeof(IFeatureModule).IsAssignableFrom(t), menu = typeof(IContextMenuProvider).IsAssignableFrom(t), pane = typeof(ISidePane).IsAssignableFrom(t), tool = typeof(IDefaultTool).IsAssignableFrom(t);
                if (!(module || menu || pane || tool) || t.GetConstructor(Type.EmptyTypes) == null) continue;
                if (tool) { defaultTool = t; continue; }
                try
                {
                    var o = Activator.CreateInstance(t);
                    if (module) Modules.Add((IFeatureModule)o); if (menu) ContextMenus.Add((IContextMenuProvider)o); if (pane) SidePanes.Add((ISidePane)o);
                }
                catch (Exception e) { System.Diagnostics.Debug.WriteLine(t + ": " + e); }
            }
        }
        /// <summary>A new instance for each view, or null when no module provides one.</summary>
        public static IDefaultTool CreateDefaultTool() { try { return defaultTool == null ? null : (IDefaultTool)Activator.CreateInstance(defaultTool); } catch { return null; } }
    }
}
