using OpenCvSharp;
using System;
using System.Collections.Generic;

namespace TrustStar.Helpers
{
    /// <summary>OpenCV 模板匹配封装：单模板快捷调用与多模板取最高分。</summary>
    public static class ImageMatcher
    {
        public static bool Match(Mat originalMat, Mat template, Rect roi, double scale, double threshold, out Rect matchedRect)
        {
            return MatchMulti(originalMat, new List<Mat> { template }, roi, scale, threshold, out matchedRect);
        }

        /// <summary>多模板匹配：原图 ROI 只转一次灰度，遍历模板取最高分是否达到阈值。</summary>
        public static bool MatchMulti(Mat originalMat, List<Mat> templates, Rect roi, double scale, double threshold, out Rect matchedRect)
        {
            matchedRect = new Rect();
            if (templates == null || templates.Count == 0) return false;

            try
            {
                Rect actualRoi = roi.Intersect(new Rect(0, 0, originalMat.Width, originalMat.Height));
                if (actualRoi.Width <= 0 || actualRoi.Height <= 0) return false;

                using var roiMat = new Mat(originalMat, actualRoi);
                using var grayRoi = new Mat();
                if (roiMat.Channels() > 1)
                    Cv2.CvtColor(roiMat, grayRoi, ColorConversionCodes.BGR2GRAY);
                else
                    roiMat.CopyTo(grayRoi);

                double highestScore = -1;
                Rect bestMatchRect = new Rect();
                bool found = false;

                foreach (var template in templates)
                {
                    if (template == null || template.Empty()) continue;

                    using var result = new Mat();
                    Cv2.MatchTemplate(grayRoi, template, result, TemplateMatchModes.CCoeffNormed);
                    Cv2.MinMaxLoc(result, out _, out double maxVal, out _, out Point maxLoc);

                    if (maxVal > highestScore)
                    {
                        highestScore = maxVal;
                        bestMatchRect = new Rect(actualRoi.X + maxLoc.X, actualRoi.Y + maxLoc.Y, template.Width, template.Height);
                        found = true;
                    }
                }

                if (found && highestScore >= threshold)
                {
                    matchedRect = bestMatchRect;
                    return true;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ImageMatcher Error: {ex.Message}");
            }
            return false;
        }
    }
}