using System.Text;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>
    /// Approximate character widths of common fonts, measured in Excel, so that sizes can be estimated on any platform
    /// without having the fonts. All numbers are relative to the font size.
    /// </summary>
    /// <param name="Ascii">The widths of the characters from space to ~ in 1/60, each as a character counted from '0'.</param>
    /// <param name="Digit">The exact width of a digit, the unit of column widths. Text in cells takes slightly more.</param>
    internal sealed record FontMetrics(string Ascii, double Kana, double Kanji, double HalfKana, double Bold, double Digit, double Line)
    {
        // Yu Gothic
        private static readonly FontMetrics YuGothic = new("""AEJUUb]<HHN]?L?NRRRRRRRRRRAA]]]PfY[[_WW]_AJ[Uj_]Y]YWW]YjYYWHUHPPPRUPURERUACPAfURUUHPEUNbNNLHHH]""", 1.042, 1.042, 0.538, 1.056, 0.5423, 1.603);
        // MS PGothic
        private static readonly FontMetrics MsPGothic = new("""C=PPPPU=CCPP=P=PPPPPPPPPPP==PPPLYWWYYRR[Y?RUR_Y]W]WUUYW_UUREPEJCJNNPNPCLP==L=]PPNNELEPNYLNL???J""", 1.007, 1.042, 0.647, 1.071, 0.5115, 1.16);
        // MS Gothic, MS Mincho and other fixed-width Japanese fonts
        private static readonly FontMetrics FixedWidth = new("""PPPPPPPOPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPPP""", 1.077, 1.077, 0.537, 1.070, 0.5115, 1.16);
        // MS PMincho
        private static readonly FontMetrics MsPMincho = new("""CCLPPPWCCCPPCPCPPPPPPPPPPPCCPPPP]YW[[UU]]AHYUbY_R_UPW[YfYWRFPFCCCLPLPN?NP??N?[PPPPHJFPNUNNL?=?P""", 1.041, 1.041, 0.646, 1.071, 0.5115, 1.16);
        // Meiryo
        private static readonly FontMetrics Meiryo = new("""FHLbWq]ALLWbFLFLWWWWWWWWWWJJbbbPq[[Y`WU]`JLYSd]`U`[WW][oYWYLWLbWWUWPWUFWW?FS?lWUWWJNHWSdSSPULUb""", 1.044, 1.044, 0.541, 1.088, 0.6107, 1.603);
        // Meiryo UI, Yu Gothic UI
        private static readonly FontMetrics MeiryoUi = new("""FHLbWq]ALLWbFLFLWWWWWWWWWWJJbbbPq[[Y`WU]`JLYSd]`U`[WW][oYWYLWLbWWUWPWUFWW?FS?lWUWWJNHWSdSSPULUb""", 0.862, 1.044, 0.541, 1.088, 0.6107, 1.364);
        // BIZ UDPGothic
        private static readonly FontMetrics BizUdpGothic = new("""FFNjbohANNQdDNDQ`W````````DDddd`m``bd[YddJS`Umdf]h`][d]mb]`QbQQDQY]Y][QY[DHWFj[[]]LUN[UhUWUQLQQ""", 1.009, 1.046, 0.542, 1.019, 0.7492, 1.127);
        // Calibri
        private static readonly FontMetrics Calibri = new("""?CJNP][=CCNN?C?HPPPPPPPPPPAANNNLhURPWNLWW?CPJfYYP[RLNYRhPNNCHCNNANPJPNCNP??L?bPPPPFHFPL]LLHCLCN""", 1.006, 1.041, 0.537, 1.026, 0.5069, 1.297);
        // Arial
        private static readonly FontMetrics Arial = new("""ACFRRhY=FFHUAFAARRRRRRRRRRAAUUURnYY]]YWb]?PYRb]bYb]YY]YqYYWAAANRFRRPRRARR??N?fRRRRFPARL]LLNFAFU""", 1.006, 1.072, 0.537, 1.045, 0.5415, 1.227);
        // Aptos Narrow
        private static readonly FontMetrics AptosNarrow = new(""";CFNP_U=CCNPACACPPPPPPPPPPAAPPPLbPRWWPNYY?CPL]YYPYRPLWPdPNNACAPJNNPNPNALP??L?bPPPPCLCPJYJJJALAP""", 1.006, 1.041, 0.537, 1.021, 0.5069, 1.297);
        // Segoe UI
        private static readonly FontMetrics SegoeUi = new("""AAHURdb?CCJ[=J=HRRRRRRRRRR==[[[LlYUW[PN[]AFUNh__R_UPP[WjURUCHC[JAPULUPCUR??N?fRUUUFJFRN]LNLC?C[""", 1.006, 1.072, 0.537, 1.091, 0.5415, 1.5);
        // Times New Roman
        private static readonly FontMetrics TimesNewRoman = new("""?AEPPdb8EEPR?C?ANNNNNNNNNNAARRRJj[YY]WR[[EH[Uh][R[YRW]]j]]UCACNPEJNJNLCLNAANA_NNNNCHANN[NLLN;NR""", 1.005, 1.073, 0.538, 1.074, 0.4730, 1.264);

        public static FontMetrics Of(string? name)
        {
            name = (name ?? "").Normalize(NormalizationForm.FormKC).Replace(" ", "").ToLowerInvariant();
            bool Has(params string[] parts) => parts.Any(name.Contains);
            if (Has("meiryoui", "yugothicui", "游ゴシックui")) return MeiryoUi;
            if (Has("meiryo", "メイリオ", "courier")) return Meiryo;
            if (Has("yugothic", "游ゴシック", "yumincho", "游明朝")) return YuGothic;
            if (Has("bizudp")) return BizUdpGothic;
            if (Has("mspmincho")) return MsPMincho;
            if (Has("msp", "msui")) return Has("明朝") ? MsPMincho : MsPGothic;
            if (Has("msgothic", "msmincho", "msゴシック", "ms明朝", "bizud", "consolas")) return FixedWidth;
            if (Has("aptosnarrow")) return AptosNarrow;
            if (Has("calibri", "carlito")) return Calibri;
            if (Has("times", "cambria", "garamond")) return TimesNewRoman;
            if (Has("arial", "helvetica", "liberation")) return Arial;
            if (Has("segoe", "aptos")) return SegoeUi;
            // Unknown Japanese fonts are mostly proportional; for others take the wider side.
            return name.Any(c => c > 0x7F) || name.StartsWith("hg") ? MsPGothic : Arial;
        }

        /// <summary>The width of a character relative to the font size; combining marks take no space.</summary>
        public double Width(Rune c)
        {
            int code = c.Value;
            if (code is >= ' ' and <= '~') return (Ascii[code - ' '] - '0') / 60.0;
            if (code < ' ' || code is 0x200B or 0x200D or 0xFEFF or >= 0xFE00 and <= 0xFE0F or >= 0x300 and <= 0x36F) return 0;
            if (code is >= 0xFF61 and <= 0xFF9F) return HalfKana;
            if (code is >= 0x3040 and <= 0x30FF) return Kana;
            return code < 0x1100 ? 0.62 : Kanji;
        }

        /// <summary>True for characters between which a line may be broken anywhere.</summary>
        public static bool IsWide(Rune c) => c.Value is >= 0x2E80 and not (>= 0xFF61 and <= 0xFF9F);
    }
}
