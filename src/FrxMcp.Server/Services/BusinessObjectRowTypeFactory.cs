using System.Collections;
using System.Reflection;
using System.Reflection.Emit;

namespace FrxMcp.Server.Services;

/// <summary>
/// Builds throwaway CLR types that FastReport can bind a <c>BusinessObjectDataSource</c> to.
/// </summary>
/// <remarks>
/// FastReport resolves business-object columns through real property descriptors (each
/// <c>Column.PropName</c> is looked up on the item type), so a <c>Dictionary&lt;string, object&gt;</c>,
/// an <c>ExpandoObject</c>, or any other dynamic bag binds as a row of empty values rather than
/// failing loudly. Emitting a type with one auto-property per template column is the only shape
/// <c>Report.RegisterData(IEnumerable, name)</c> actually reads.
///
/// Assemblies are created with <see cref="AssemblyBuilderAccess.RunAndCollect"/> so each render's
/// type becomes collectible once the report is done; emitting is cheap relative to rendering, so
/// no cache is kept and the process cannot accumulate types across requests.
/// </remarks>
internal static class BusinessObjectRowTypeFactory
{
    /// <summary>
    /// Emits a sealed type exposing one read/write auto-property per column. Value-type columns
    /// are widened to <see cref="Nullable{T}"/> so an absent or null JSON value stays blank in the
    /// report instead of rendering the type's default (a bare <c>0</c> for numeric columns).
    /// </summary>
    public static Type CreateRowType(string dataSourceName, IReadOnlyList<(string Name, Type Type)> columns)
    {
        var assemblyName = new AssemblyName($"FrxRuntimeRows_{Guid.NewGuid():N}");
        var assembly = AssemblyBuilder.DefineDynamicAssembly(assemblyName, AssemblyBuilderAccess.RunAndCollect);
        var module = assembly.DefineDynamicModule(assemblyName.Name!);
        var typeBuilder = module.DefineType(
            $"{SanitizeTypeName(dataSourceName)}Row",
            TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.Sealed);

        foreach (var (name, type) in columns)
        {
            DefineAutoProperty(typeBuilder, name, ToNullable(type));
        }

        return typeBuilder.CreateType();
    }

    /// <summary>
    /// Creates a <c>List&lt;rowType&gt;</c>. FastReport inspects the enumerable's element type, so a
    /// plain <c>ArrayList</c> or <c>List&lt;object&gt;</c> would leave it with nothing to reflect over.
    /// </summary>
    public static IList CreateRowList(Type rowType)
    {
        return (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(rowType))!;
    }

    public static Type ToNullable(Type type)
    {
        return type.IsValueType && Nullable.GetUnderlyingType(type) is null
            ? typeof(Nullable<>).MakeGenericType(type)
            : type;
    }

    private static void DefineAutoProperty(TypeBuilder typeBuilder, string name, Type type)
    {
        var field = typeBuilder.DefineField($"_{name}", type, FieldAttributes.Private);
        var property = typeBuilder.DefineProperty(name, PropertyAttributes.None, type, null);

        const MethodAttributes accessorAttributes =
            MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig;

        var getter = typeBuilder.DefineMethod($"get_{name}", accessorAttributes, type, Type.EmptyTypes);
        var getterIl = getter.GetILGenerator();
        getterIl.Emit(OpCodes.Ldarg_0);
        getterIl.Emit(OpCodes.Ldfld, field);
        getterIl.Emit(OpCodes.Ret);
        property.SetGetMethod(getter);

        var setter = typeBuilder.DefineMethod($"set_{name}", accessorAttributes, null, [type]);
        var setterIl = setter.GetILGenerator();
        setterIl.Emit(OpCodes.Ldarg_0);
        setterIl.Emit(OpCodes.Ldarg_1);
        setterIl.Emit(OpCodes.Stfld, field);
        setterIl.Emit(OpCodes.Ret);
        property.SetSetMethod(setter);
    }

    private static string SanitizeTypeName(string name)
    {
        var sanitized = new string([.. name.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_')]);
        return string.IsNullOrEmpty(sanitized) || char.IsDigit(sanitized[0]) ? $"_{sanitized}" : sanitized;
    }
}
