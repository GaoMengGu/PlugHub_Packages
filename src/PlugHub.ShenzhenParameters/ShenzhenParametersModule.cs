using System.Collections.Generic;
using PlugHub.Contracts.Features;
using PlugHub.Contracts.Modules;

namespace PlugHub.ShenzhenParameters
{
    public sealed class ShenzhenParametersModule : IPlugHubModule
    {
        private const string ModuleId = "plughub.modules.shenzhen-parameters";
        private const string FeatureId = ModuleId + ".assign";
        private const string Description = "按深圳施工图 BIM 交付标准匹配构件、创建参数、检查属性并批量补缺。";

        public ModuleDescriptor Describe() => new ModuleDescriptor
        {
            Id = ModuleId,
            Name = "土建工具",
            Description = Description,
            Order = 396,
            Tags = new[] { "civil", "shenzhen", "bim", "parameter", "revit-api" },
            Features = new List<FeatureDescriptor>
            {
                new FeatureDescriptor
                {
                    Id = FeatureId,
                    ModuleId = ModuleId,
                    Name = "深圳智能赋参",
                    Description = Description,
                    Category = "civil",
                    Group = "土建工具",
                    Tags = new[] { "civil", "shenzhen", "bim", "parameter" },
                    ButtonSize = "large",
                    Order = 396,
                    CommandKey = FeatureId,
                    CommandAssembly = "dist/PlugHub.ShenzhenParameters.dll",
                    CommandType = typeof(ShenzhenParametersCommand).FullName!,
                    IconPath = "icons/shenzhen-parameters.png"
                }
            }
        };

        public void Initialize(IModuleContext context) { }

        public void Shutdown() { }
    }
}
