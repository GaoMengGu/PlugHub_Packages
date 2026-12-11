using System;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace PlugHub.ShenzhenParameters
{
    [Transaction(TransactionMode.Manual)]
    public sealed class ShenzhenParametersCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var application = commandData.Application;
            var uiDocument = application.ActiveUIDocument;
            if (uiDocument == null || uiDocument.Document.IsFamilyDocument || uiDocument.Document.IsReadOnly)
            {
                TaskDialog.Show("深圳智能赋参", "请打开可编辑的 Revit 项目。");
                return Result.Cancelled;
            }

            try
            {
                var standard = ShenzhenStandard.Load();
                var selected = uiDocument.Selection.GetElementIds().Count > 0;
                var model = RevitParameters.GetModel(uiDocument);
                if (model.Count == 0)
                {
                    TaskDialog.Show("深圳智能赋参", selected ? "当前选择中没有可处理的模型构件。" : "项目中没有可处理的模型构件。");
                    return Result.Cancelled;
                }

                using var form = new ShenzhenParametersForm(standard, new RevitParameters(uiDocument.Document), model, selected);
                form.ShowDialog(new RevitOwner(application.MainWindowHandle));
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = "深圳智能赋参无法打开。\n" + ex.Message;
                return Result.Failed;
            }
        }

        private sealed class RevitOwner : IWin32Window
        {
            internal RevitOwner(IntPtr handle) => Handle = handle;
            public IntPtr Handle { get; }
        }
    }
}
