// Only the model metadata consumed by ModelItem. The validation executable runs without Revit.
namespace Autodesk.Revit.DB
{
    internal enum BuiltInCategory
    {
        OST_GenericModel, OST_MechanicalEquipment, OST_DuctTerminal, OST_DuctAccessory, OST_DuctFitting,
        OST_DuctCurves, OST_FlexDuctCurves, OST_PipeCurves, OST_FlexPipeCurves, OST_PipeAccessory,
        OST_PipeFitting, OST_Sprinklers, OST_PlumbingFixtures, OST_FabricationPipework, OST_PipeInsulations,
        OST_CableTray, OST_CableTrayFitting
    }

    internal enum ParameterType { Text, Length, Number }
    internal enum BuiltInParameter { ROOM_NAME }

    internal class Element
    {
        internal string Name { get; set; } = "";
        internal ElementId Id { get; } = new ElementId();
        internal Category Category { get; } = new Category();
        internal Document Document { get; } = new Document();
        internal ElementId GetTypeId() => Id;
        internal Parameter? get_Parameter(BuiltInParameter parameter) => null;
    }

    internal class ElementType : Element
    {
        internal string FamilyName { get; set; } = "";
    }

    internal class ElementId
    {
        internal int IntegerValue { get; set; }
    }

    internal class Document
    {
        internal ElementType? Type { get; set; }
        internal Element? GetElement(ElementId id) => Type;
    }

    internal class Category
    {
        internal ElementId Id { get; } = new ElementId();
        internal string Name => ((BuiltInCategory)Id.IntegerValue).ToString();
    }

    internal class Parameter
    {
        internal string? AsString() => null;
    }

    internal class FamilyInstance : Element { }
    internal class DirectShape : Element { }
    internal class MEPCurve : Element { }
    internal class MEPSystem : Element { }
    internal class Level : Element { }
    internal class SpatialElement : Element { }
    internal class ProjectInfo : Element { }
    internal class FabricationPart : Element { }
    internal class InsulationLiningBase : Element { }
}

namespace Autodesk.Revit.DB.Plumbing
{
    internal class PipingSystem : MEPSystem { }
}

namespace Autodesk.Revit.DB.Electrical
{
    internal class ElectricalSystem : MEPSystem { }
}
