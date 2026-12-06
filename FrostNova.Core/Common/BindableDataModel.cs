using CommunityToolkit.Mvvm.ComponentModel;
using FrostNova.Core.JsonData;
using FrostNova.Core.TypeToolkit;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

namespace FrostNova.Core.Common
{

    public abstract class BindableDataModel<T> : BindableBase where T: class, new()
    {
        public abstract string GetSavePath();


        /// <summary>保存先のファイルから読み込む。ファイルが無ければ既定値のインスタンスを返す。</summary>
        /// <remarks>
        /// 判定していた型が <see cref="AbstractDataModel{T}"/>（別系統の基底クラス）だったため、
        /// この <see cref="BindableDataModel{T}"/> を継承した型では常に false になり、
        /// ファイルを読まずに空のインスタンスを返していた。
        /// </remarks>
        public static T LoadSettings()
        {
            var ss = new T();
            if (ss is BindableDataModel<T> model)
            {
                return model.Load();
            }
            else
            {
                return ss;
            }
        }

        public T Load()
        {
            return LoadFromFile(GetSavePath());
        }

        public virtual T LoadFromFile(string filePath)
        {
            string? jsonText = null;

            if (System.IO.File.Exists(filePath))
            {
                jsonText = System.IO.File.ReadAllText(filePath);
            }

            return LoadFromJsonText(jsonText);

        }

        public virtual T LoadFromJsonText(string? text)
        {
           var val = JsonDataHelper.LoadFromJsonText<T>(text) ?? new T();

            DeepCloneHelper.CopyProperty<BindableDataModel<T>>((BindableDataModel<T>)(object)val, this);

            return val;
        }
        public string ToJsonText()
        {
            return System.Text.Json.JsonSerializer.Serialize(this, typeof(T));
        }

        public virtual void Save()
        {
            SaveAs(GetSavePath());
        }
        public virtual void SaveAs(string filePath)
        {
            var isFormat = this.GetType().GetCustomAttribute<JsonFormatAttribute>() != null;

            JsonDataHelper.SaveToFile(filePath, this, typeof(T), isFormat);
        }
    }
}
