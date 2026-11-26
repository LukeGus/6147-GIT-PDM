using System;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using Frc6147.Pdm.Core;

namespace Frc6147.Pdm.AddIn
{
    // Events for one open document. Handlers stay short; anything that shows UI or runs Git happens after the event returns.
    internal sealed class DocWatch
    {
        private readonly PdmApp _app;
        private readonly PartDoc _part;
        private readonly AssemblyDoc _asm;
        private readonly DrawingDoc _drw;
        private bool _asked;

        public ModelDoc2 Doc { get; }

        public DocWatch(PdmApp app, ModelDoc2 doc)
        {
            _app = app;
            Doc = doc;
            switch (doc)
            {
                case PartDoc p:
                    _part = p;
                    p.ModifyNotify += OnModify;
                    p.FileSavePostNotify += OnSaved;
                    p.DestroyNotify2 += OnDestroy;
                    break;
                case AssemblyDoc a:
                    _asm = a;
                    a.ModifyNotify += OnModify;
                    a.FileSavePostNotify += OnSaved;
                    a.DestroyNotify2 += OnDestroy;
                    a.AddItemNotify += OnAddItem;
                    break;
                case DrawingDoc d:
                    _drw = d;
                    d.ModifyNotify += OnModify;
                    d.FileSavePostNotify += OnSaved;
                    d.DestroyNotify2 += OnDestroy;
                    break;
            }
        }

        public void Detach()
        {
            if (_part != null) { _part.ModifyNotify -= OnModify; _part.FileSavePostNotify -= OnSaved; _part.DestroyNotify2 -= OnDestroy; }
            if (_asm != null)
            {
                _asm.ModifyNotify -= OnModify; _asm.FileSavePostNotify -= OnSaved; _asm.DestroyNotify2 -= OnDestroy; _asm.AddItemNotify -= OnAddItem;
            }
            if (_drw != null) { _drw.ModifyNotify -= OnModify; _drw.FileSavePostNotify -= OnSaved; _drw.DestroyNotify2 -= OnDestroy; }
        }

        private string PathNow()
        {
            try { return Doc.GetPathName(); } catch { return null; }
        }

        // Editing a vault file you have not checked out: offer to check it out (G1 showed this works without reopening).
        // The file can be open read-write without a check out, for example right after a check in, so the app decides.
        private int OnModify()
        {
            if (_asked) return 0;
            _asked = true;
            bool ro;
            try { ro = Doc.IsOpenedReadOnly(); } catch { ro = false; }
            var path = PathNow();
            _app.Post(() => _app.OfferCheckOut(path, this, ro));
            return 0;
        }

        // After a check out, check in or undo the file can be asked about again.
        public void Reset() => _asked = false;

        // A save changes the file's status (changed, not checked in).
        private int OnSaved(int saveType, string fileName)
        {
            _app.Post(_app.SoonRefreshLocal);
            return 0;
        }

        // A part or assembly from outside the vault was put into a vault assembly.
        private int OnAddItem(int entityType, string itemName)
        {
            if (entityType != (int)swNotifyEntityType_e.swNotifyComponent) return 0;
            var asmPath = PathNow();
            _app.Post(() =>
            {
                try
                {
                    var comp = _asm.GetComponentByName(itemName) as Component2;
                    _app.CheckInsertedComponent(asmPath, comp?.GetPathName());
                }
                catch (Exception ex) { Log.Error("AddItem", ex); }
            });
            return 0;
        }

        private int OnDestroy(int destroyType)
        {
            if (destroyType == (int)swDestroyNotifyType_e.swDestroyNotifyDestroy)
            {
                Detach();
                _app.Forget(this);
            }
            return 0;
        }
    }
}
