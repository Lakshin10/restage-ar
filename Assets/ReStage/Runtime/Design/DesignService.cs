// ReStage: loads the catalog/styles, runs the layout solver for every room x style on worker threads,
// and saves/loads apartment.json files.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ReStage.Core;
using UnityEngine;

namespace ReStage
{
    public class DesignService
    {
        public Catalog catalog;
        public SolverSettings settings = new SolverSettings();

        Task<List<DesignJobResult>> m_Task;
        int m_Done, m_Total;
        Apartment m_Target;

        public bool Running => m_Task != null && !m_Task.IsCompleted;
        public float Progress => m_Total == 0 ? 1f : m_Done / (float)m_Total;
        public string ProgressText => $"{m_Done}/{m_Total} room-style layouts";

        public static Catalog LoadCatalog()
        {
            var cat = Resources.Load<TextAsset>("ReStage/catalog");
            var sty = Resources.Load<TextAsset>("ReStage/styles");
            if (cat == null || sty == null) throw new Exception("ReStage: Resources/ReStage/catalog.json or styles.json missing");
            return Catalog.FromJson(cat.text, sty.text);
        }

        /// <summary>Starts generating designs for all rooms x styles (skips existing ones unless force).</summary>
        public void Start(Apartment apt, bool force)
        {
            if (Running) return;
            m_Target = apt;
            var jobs = new List<(Room room, StylePreset style)>();
            foreach (var r in apt.rooms)
                foreach (var s in catalog.styles)
                    if (force || !r.designs.ContainsKey(s.id)) jobs.Add((r, s));
            m_Done = 0; m_Total = jobs.Count;
            var cat = catalog; var st = settings;
            m_Task = Task.Run(() =>
            {
                var results = new DesignJobResult[jobs.Count];
                Parallel.For(0, jobs.Count, k =>
                {
                    results[k] = DesignGenerator.Generate(jobs[k].room, jobs[k].style, cat, st);
                    Interlocked.Increment(ref m_Done);
                });
                return results.ToList();
            });
        }

        /// <summary>Call from Update. When the job finishes, stores designs into the apartment (main thread) and returns the results.</summary>
        public List<DesignJobResult> Poll()
        {
            if (m_Task == null || !m_Task.IsCompleted) return null;
            var t = m_Task; m_Task = null;
            if (t.IsFaulted) { Debug.LogException(t.Exception); return new List<DesignJobResult>(); }
            foreach (var res in t.Result) m_Target.GetRoom(res.roomId).designs[res.styleId] = res.design;
            if (m_Target.activeStyle == null || catalog.Style(m_Target.activeStyle) == null) m_Target.activeStyle = catalog.styles.FirstOrDefault()?.id;
            return t.Result;
        }

        /// <summary>Re-solves one room in one style synchronously (used by the "Re-arrange" button).</summary>
        public DesignJobResult RegenerateRoom(Room room, string styleId, int seed)
        {
            var style = catalog.Style(styleId);
            if (style == null) return null;
            var s = new SolverSettings { seed = seed, iterationsPerItem = settings.iterationsPerItem, greedyCandidates = settings.greedyCandidates, restarts = settings.restarts, weights = settings.weights };
            var res = DesignGenerator.Generate(room, style, catalog, s);
            // keep the user's paint choices
            if (room.designs.TryGetValue(styleId, out var old))
            {
                res.design.wallMaterials = old.wallMaterials;
                res.design.floorMaterial = old.floorMaterial;
            }
            room.designs[styleId] = res.design;
            return res;
        }
    }

    public static class ApartmentStore
    {
        public static string Folder => Path.Combine(Application.persistentDataPath, "apartments");

        public static Apartment LoadDemo()
        {
            var t = Resources.Load<TextAsset>("ReStage/demo_apartment");
            return t != null ? Apartment.FromJson(t.text) : null;
        }

        public static string Save(Apartment apt, string fileName = null)
        {
            Directory.CreateDirectory(Folder);
            fileName = fileName ?? $"apartment_{DateTime.Now:yyyyMMdd_HHmmss}.json";
            string path = Path.Combine(Folder, fileName);
            File.WriteAllText(path, apt.ToJson());
            File.WriteAllText(Path.Combine(Folder, "latest.json"), apt.ToJson());
            return path;
        }

        public static Apartment LoadLatest()
        {
            string path = Path.Combine(Folder, "latest.json");
            return File.Exists(path) ? Apartment.FromJson(File.ReadAllText(path)) : null;
        }
    }
}
