using System.Reflection;
using KcpSyncCore.Runtime;
using NUnit.Framework;

namespace KcpSyncCore.Runtime.Tests
{
    public sealed class DemoLocalizationTests
    {
        [Test]
        public void Toggle_ExposesCompleteTextPacks_AndRestoresOriginalLanguage()
        {
            DemoLanguage originalLanguage = DemoLocalization.Language;

            try
            {
                DemoTextPack firstPack = DemoLocalization.Text;
                AssertAllStringsPopulated(firstPack, originalLanguage.ToString());

                DemoLocalization.Toggle();
                Assert.That(DemoLocalization.Language, Is.Not.EqualTo(originalLanguage));

                DemoTextPack secondPack = DemoLocalization.Text;
                AssertAllStringsPopulated(secondPack, DemoLocalization.Language.ToString());
                Assert.That(secondPack.Header.Title, Is.Not.EqualTo(firstPack.Header.Title));
                Assert.That(secondPack.Help.Controls, Is.Not.EqualTo(firstPack.Help.Controls));
                Assert.That(secondPack.Scene.PredictedLane, Is.Not.EqualTo(firstPack.Scene.PredictedLane));
            }
            finally
            {
                // 测试会触碰 PlayerPrefs；无论断言是否失败，都恢复用户进入测试前的语言。
                if (DemoLocalization.Language != originalLanguage)
                {
                    DemoLocalization.Toggle();
                }
            }

            Assert.That(DemoLocalization.Language, Is.EqualTo(originalLanguage));
        }

        private static void AssertAllStringsPopulated<T>(T value, string path)
        {
            // 反射只存在于 Editor 测试，用来让未来新增字段自动进入完整性检查；运行时查表不使用反射。
            FieldInfo[] fields = typeof(T).GetFields(BindingFlags.Instance | BindingFlags.Public);
            for (int i = 0; i < fields.Length; i++)
            {
                FieldInfo field = fields[i];
                object fieldValue = field.GetValue(value);
                string fieldPath = path + "." + field.Name;

                if (field.FieldType == typeof(string))
                {
                    Assert.That((string)fieldValue, Is.Not.Null.And.Not.Empty, fieldPath);
                }
                else if (field.FieldType.IsValueType)
                {
                    MethodInfo method = typeof(DemoLocalizationTests)
                        .GetMethod(nameof(AssertAllStringsPopulated), BindingFlags.Static | BindingFlags.NonPublic)
                        .MakeGenericMethod(field.FieldType);
                    method.Invoke(null, new[] { fieldValue, fieldPath });
                }
            }
        }
    }
}
