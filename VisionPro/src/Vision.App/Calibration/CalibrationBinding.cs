namespace VisionPro
{
    /// <summary>解析配方綁定的校正版本並建立供執行快照使用的獨立副本。</summary>
    internal static class CalibrationBinding
    {
        /// <summary>確認配方參照存在且有效，並將校正資料複製到發布快照。</summary>
        internal static PublishedRecipe Resolve(PublishedRecipe recipe, CalibrationRepository repository, DateTimeOffset now)
        {
            ArgumentNullException.ThrowIfNull(recipe);
            ArgumentNullException.ThrowIfNull(repository);

            if(recipe.Recipe.CalibrationReference is not { } reference)
            {
                return recipe;
            }
            return recipe with { Calibration = Resolve(reference, repository, now) };
        }

        /// <summary>載入單一校正參照並確認仍在有效期間，回傳供執行快照使用的獨立副本。</summary>
        internal static CalibrationVersion Resolve(CalibrationReference reference, CalibrationRepository repository, DateTimeOffset now)
        {
            ArgumentNullException.ThrowIfNull(repository);

            if(reference.Id == Guid.Empty || reference.Version <= 0)
            {
                throw new InvalidOperationException("配方綁定的校正識別碼或版本無效。");
            }
            CalibrationVersion calibration;

            try
            {
                calibration = repository.Load(reference.Id, reference.Version);
            }
            catch(Exception error) when(error is FileNotFoundException or DirectoryNotFoundException)
            {
                throw new InvalidOperationException("配方綁定的校正版本不存在。", error);
            }
            calibration.RequireEffective(now);
            var model   = calibration.Model with { Matrix = calibration.Model.Matrix.ToArray(), Distortion = calibration.Model.Distortion.ToArray(), ViewErrors = calibration.Model.ViewErrors.ToArray() };
            var samples = calibration.Samples.Select(sample => sample with { }).ToArray();
            return calibration with { Model = model, Samples = samples };
        }
    }
}
