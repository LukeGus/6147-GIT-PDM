using System;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace Frc6147.PdmSpike
{
    // Hooks the per document events we need later: before save, after save, modify, close.
    internal sealed class DocWatch
    {
        private readonly SpikeAddin _owner;
        private readonly PartDoc _part;
        private readonly AssemblyDoc _asm;
        private readonly DrawingDoc _drw;
        private readonly string _name;
        private bool _askedCheckOut;

        public ModelDoc2 Doc { get; }

        public DocWatch(SpikeAddin owner, ModelDoc2 doc)
        {
            _owner = owner;
            Doc = doc;
            _name = doc.GetTitle();
            switch (doc)
            {
                case PartDoc p:
                    _part = p;
                    p.FileSaveNotify += OnSave;
                    p.FileSaveAsNotify2 += OnSaveAs;
                    p.FileSavePostNotify += OnSavePost;
                    p.ModifyNotify += OnModify;
                    p.DestroyNotify2 += OnDestroy;
                    break;
                case AssemblyDoc a:
                    _asm = a;
                    a.FileSaveNotify += OnSave;
                    a.FileSaveAsNotify2 += OnSaveAs;
                    a.FileSavePostNotify += OnSavePost;
                    a.ModifyNotify += OnModify;
                    a.DestroyNotify2 += OnDestroy;
                    break;
                case DrawingDoc d:
                    _drw = d;
                    d.FileSaveNotify += OnSave;
                    d.FileSaveAsNotify2 += OnSaveAs;
                    d.FileSavePostNotify += OnSavePost;
                    d.ModifyNotify += OnModify;
                    d.DestroyNotify2 += OnDestroy;
                    break;
            }
            Log.Write("Watching " + _name + ", read only " + doc.IsOpenedReadOnly() + ", view only " + doc.IsOpenedViewOnly() +
                      ", path " + doc.GetPathName());
        }

        public void Detach()
        {
            if (_part != null)
            {
                _part.FileSaveNotify -= OnSave;
                _part.FileSaveAsNotify2 -= OnSaveAs;
                _part.FileSavePostNotify -= OnSavePost;
                _part.ModifyNotify -= OnModify;
                _part.DestroyNotify2 -= OnDestroy;
            }
            if (_asm != null)
            {
                _asm.FileSaveNotify -= OnSave;
                _asm.FileSaveAsNotify2 -= OnSaveAs;
                _asm.FileSavePostNotify -= OnSavePost;
                _asm.ModifyNotify -= OnModify;
                _asm.DestroyNotify2 -= OnDestroy;
            }
            if (_drw != null)
            {
                _drw.FileSaveNotify -= OnSave;
                _drw.FileSaveAsNotify2 -= OnSaveAs;
                _drw.FileSavePostNotify -= OnSavePost;
                _drw.ModifyNotify -= OnModify;
                _drw.DestroyNotify2 -= OnDestroy;
            }
        }

        // Returning 1 from a pre-notify asks SOLIDWORKS to cancel. The pane's "Block save" box tests that.
        private int OnSave(string fileName)
        {
            var block = _owner.BlockSave;
            Log.Write("EVENT FileSaveNotify (before save): " + fileName + (block ? ", returning 1 to block it" : ""));
            return block ? 1 : 0;
        }

        private int OnSaveAs(string fileName)
        {
            Log.Write("EVENT FileSaveAsNotify2 (before save as): " + fileName);
            return 0;
        }

        private int OnSavePost(int saveType, string fileName)
        {
            Log.Write("EVENT FileSavePostNotify: " + fileName + ", type " + saveType + ", read only on disk " + IsReadOnlyOnDisk(fileName));
            return 0;
        }

        private int OnModify()
        {
            bool readOnly;
            try { readOnly = Doc.IsOpenedReadOnly(); } catch { readOnly = false; }
            Log.Write("EVENT ModifyNotify: " + Title() + ", read only " + readOnly);
            if (readOnly && !_askedCheckOut)
            {
                _askedCheckOut = true;
                // Ask after SOLIDWORKS finishes the edit, not inside its event.
                PaneHost.Post(() => _owner.OfferCheckOut(this));
            }
            return 0;
        }

        private int OnDestroy(int destroyType)
        {
            Log.Write("EVENT DestroyNotify2 (close): " + Title() + ", " + (swDestroyNotifyType_e)destroyType);
            if (destroyType == (int)swDestroyNotifyType_e.swDestroyNotifyDestroy)
            {
                Detach();
                _owner.Forget(this);
            }
            return 0;
        }

        // New documents get their real name on first save, so read it each time.
        private string Title()
        {
            try { return Doc.GetTitle(); } catch { return _name; }
        }

        private static bool IsReadOnlyOnDisk(string path)
        {
            try { return File.Exists(path) && new FileInfo(path).IsReadOnly; } catch { return false; }
        }
    }
}
