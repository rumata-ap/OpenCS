namespace CSground.Formats.Sld;

/// <summary>Писатель бинарного формата модели грунта ЛИРА-ГРУНТ (*.sld).</summary>
public static class SldWriter
{
    /// <summary>Записывает документ SLD в файл.</summary>
    public static void Write(SoilDocument doc, string filePath)
    {
        using var stream = File.Create(filePath);
        Write(doc, stream);
    }

    /// <summary>Записывает документ SLD в поток.</summary>
    public static void Write(SoilDocument doc, Stream stream)
    {
        using var writer = new MfcArchiveWriter(stream);

        // 1. Сигнатура и версия
        writer.WriteCString(doc.Header);
        writer.WriteUInt32(doc.Version);

        // 2. Глобальные параметры
        if (doc.Version > 0x1000022)
        {
            writer.WriteSingle(doc.LimitDepth);
            writer.WriteSingle(doc.F2);
            writer.WriteInt32(doc.NormativeCode + 0x41CA);
        }

        writer.WriteSingle(doc.P3e6);
        writer.WriteSingle(doc.Lambda);
        writer.WriteUInt32(doc.U1);
        writer.WriteUInt32(doc.U2);
        writer.WriteUInt32(doc.U3);
        writer.WriteUInt32(doc.U4);
        writer.WriteUInt16(doc.UShortVal);

        // 3. Скважины
        writer.WriteInt32(doc.Drills.Count);
        foreach (var drill in doc.Drills)
        {
            writer.WriteInt32(drill.Dw0);
            writer.WriteSingle(drill.X);
            writer.WriteSingle(drill.Y);
            writer.WriteSingle(drill.ZMouth);
            writer.WriteSingle(drill.Depth);

            writer.WriteInt32(drill.Sk1);
            writer.WriteSingle(drill.Fx);
            writer.WriteSingle(drill.Fy);
            writer.WriteInt32(drill.Sk2);
            writer.WriteByte(drill.Flag);

            if (drill.Flag != 0)
                writer.WriteBytes(drill.FlagBytes ?? new byte[16]);

            writer.WriteInt32(drill.Interfaces.Count);
            foreach (var inter in drill.Interfaces)
            {
                writer.WriteSingle(inter.ElevationZ);
                writer.WriteSingle(inter.F1);
                writer.WriteInt32(inter.IgeId);
                writer.WriteInt32(inter.Flags);
                writer.WriteInt32(inter.ExtraDwords.Count);
                foreach (int ed in inter.ExtraDwords)
                    writer.WriteInt32(ed);
            }

            writer.WriteInt32(drill.Strata.Count);
            foreach (var stratum in drill.Strata)
            {
                writer.WriteInt32(stratum.IgeId);
                writer.WriteSingle(stratum.AbsoluteZ);
                writer.WriteSingle(stratum.CumulativeDepth);
                writer.WriteSingle(stratum.Thickness);
            }

            writer.WriteInt32(drill.EndDword);
        }

        // 4. Нагрузки и контуры фундаментов
        writer.WriteInt32(doc.Loads.Count);
        foreach (var load in doc.Loads)
        {
            writer.WriteInt32(load.Id);
            writer.WriteSingle(load.Pressure);
            writer.WriteSingle(load.ZBase);
            writer.WriteSingle(load.Flt0);
            writer.WriteSingle(load.Flt1);
            writer.WriteSingle(load.Flt2);
            writer.WriteSingle(load.Flt3);
            writer.WriteSingle(load.BaseX);
            writer.WriteSingle(load.BaseY);
            writer.WriteInt16(load.ShortVal);
            writer.WriteUInt32(load.U1);

            if (doc.Version > 0x1000004)
                writer.WriteUInt32(load.U2);
            if (doc.Version > 0x1000032)
            {
                writer.WriteUInt32(load.U3);
                writer.WriteUInt32(load.U4);
            }

            writer.WriteUInt32(load.U5);
            writer.WriteUInt32(load.FDwords.Length > 0 ? load.FDwords[0] : 0);
            writer.WriteUInt32(load.FDwords.Length > 1 ? load.FDwords[1] : 0);
            writer.WriteUInt32(load.FDwords.Length > 2 ? load.FDwords[2] : 0);

            writer.WriteInt32(load.Points.Count);
            foreach (var pt in load.Points)
            {
                writer.WriteSingle(pt.X);
                writer.WriteSingle(pt.Y);
            }

            writer.WriteInt32(load.SubItems.Count);
            foreach (int sub in load.SubItems)
                writer.WriteInt32(sub);
        }

        // 5. Типы грунтов (ИГЭ)
        writer.WriteInt32(doc.SoilTypes.Count);
        foreach (var st in doc.SoilTypes)
        {
            writer.WriteInt32(st.Id);
            writer.WriteCString(st.Name);

            byte[] rawParams = st.RawParams is { Length: 56 }
                ? (byte[])st.RawParams.Clone()
                : new byte[56];

            BitConverter.TryWriteBytes(rawParams.AsSpan(4, 4), (int)st.Color);
            BitConverter.TryWriteBytes(rawParams.AsSpan(28, 4), st.E);
            BitConverter.TryWriteBytes(rawParams.AsSpan(32, 4), st.Nu);
            BitConverter.TryWriteBytes(rawParams.AsSpan(36, 4), st.Gamma);
            BitConverter.TryWriteBytes(rawParams.AsSpan(40, 4), st.C);
            BitConverter.TryWriteBytes(rawParams.AsSpan(48, 4), st.Phi);
            BitConverter.TryWriteBytes(rawParams.AsSpan(52, 4), st.LimitPressure);

            writer.WriteBytes(rawParams);
        }

        // 6. Сырой хвост
        if (doc.TrailingData is { Length: > 0 })
            writer.WriteBytes(doc.TrailingData);

        writer.Flush();
    }
}
