using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Autodesk.AutoCAD.Runtime;

namespace C3DPlugin
{
    public class PluginExtension : IExtensionApplication
    {
        public void Initialize()
        {
            RibbonUi.Start();
        }

        public void Terminate()
        {
            RibbonUi.Stop();
        }
    }
}
