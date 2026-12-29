namespace Leafline.Core.Fonts
{
    internal static class FontNames
    {
        /// <summary>Family for the resource names that viewers use in /DA strings.</summary>
        public static string FromResource(string res)
        {
            if (string.IsNullOrEmpty(res)) return "Helvetica";
            switch (res)
            {
                case "Helv": case "HeBo": case "HeOb": case "HeBO": case "helv": case "F1": return "Helvetica";
                case "TiRo": case "TiBo": case "TiIt": case "TiBI": case "Times-Roman": return "Times New Roman";
                case "Cour": case "CoBo": case "CoOb": case "CoBO": return "Courier New";
                case "ZaDb": case "Symb": return "Helvetica";
                default: return res.StartsWith("LF", System.StringComparison.Ordinal) ? "Helvetica" : res.Split(',')[0];
            }
        }
    }
}
