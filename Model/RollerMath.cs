using System;

namespace Testbench.Model
{
    /// <summary>
    /// 滚筒 / 电机之间的物理量换算。
    /// 线速度 v(km/h) = 转速 n(rpm) × π × D(m) × 60 / 1000
    /// 机械功率 P(kW) = 转矩 T(N·m) × 转速 n(rpm) × 2π / 60 / 1000
    /// </summary>
    public static class RollerMath
    {
        public const double MinDiameterMm = 20.0;
        public const double MaxDiameterMm = 2000.0;

        /// <summary>滚筒周长，单位 m。</summary>
        public static double CircumferenceMeters(double diameterMm) =>
            Math.PI * Math.Max(MinDiameterMm, diameterMm) / 1000.0;

        /// <summary>转速 → 线速度（km/h）。</summary>
        public static double RpmToKmh(double rpm, double diameterMm) =>
            rpm * CircumferenceMeters(diameterMm) * 60.0 / 1000.0;

        /// <summary>线速度（km/h）→ 转速。</summary>
        public static double KmhToRpm(double kmh, double diameterMm)
        {
            double c = CircumferenceMeters(diameterMm);
            return c <= 0 ? 0 : kmh * 1000.0 / (c * 60.0);
        }

        /// <summary>转矩百分比（相对额定转矩）→ N·m。</summary>
        public static double PercentToNm(double percent, double ratedTorqueNm) =>
            percent / 100.0 * ratedTorqueNm;

        /// <summary>N·m → 转矩百分比（相对额定转矩）。</summary>
        public static double NmToPercent(double nm, double ratedTorqueNm) =>
            ratedTorqueNm <= 0.0001 ? 0 : nm / ratedTorqueNm * 100.0;

        /// <summary>机械功率 kW。</summary>
        public static double PowerKw(double torqueNm, double rpm) =>
            torqueNm * rpm * 2.0 * Math.PI / 60.0 / 1000.0;
    }
}
