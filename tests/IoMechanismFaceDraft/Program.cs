using System;
using MechMindExportTool;

static void Check(bool passed, string error)
{
    if (!passed) throw new Exception(error);
}

static void Reject(Action action)
{
    try { action(); }
    catch (InvalidOperationException) { return; }
    throw new Exception("The drop should have been rejected.");
}

var draft = new IoMechanismFaceDraft();
Reject(() => draft.Bind(2, "flip"));
draft.Select(2);
Reject(() => draft.Bind(4, "flip"));
Check(draft.Face == 2 && draft.LinkId == "", "An invalid drop must not change the draft.");
draft.Bind(2, "flip");
Check(draft.Undo() && draft.Face == 2 && draft.LinkId == "", "Undoing a drop must leave the face selected.");
draft.Bind(2, "flip");
draft.Reset(2, "flip");

draft.Select(4);
Check(draft.LinkId == "flip", "Selecting a replacement face must preserve the saved module.");
Check(draft.Undo() && draft.Face == 2 && draft.LinkId == "flip", "Undoing a replacement must restore the original face.");
draft.Detach();
Check(draft.Face == 2 && draft.LinkId == "", "Unbinding a module must preserve the selected surface.");
Check(draft.Undo() && draft.LinkId == "flip", "Undoing an unbind must restore the module.");

var other = new IoMechanismFaceDraft();
other.Select(1);
other.Bind(1, "other");
Check(draft.Face == 2 && draft.LinkId == "flip", "Mechanism slots must have independent drafts.");
Console.WriteLine("IO mechanism drafts: 8 checks passed.");
