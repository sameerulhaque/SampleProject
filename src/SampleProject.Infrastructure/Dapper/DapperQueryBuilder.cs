using Azure;
using Azure.Core;
using Dapper;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Newtonsoft.Json;
using SampleProject.Infrastructure.Caching;
using SampleProject.Infrastructure.EF.Entities;
using SampleProject.Infrastructure.Exceptions;
using SampleProject.Shared.Models;
using SampleProject.Shared.Models.Misc;
using System;
using System.Collections.Generic;
using System.Data;
using System.Dynamic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;


namespace SampleProject.Infrastructure.Dapper
{
    public class DapperQueryBuilder
    {
        private readonly IDapperDbConnectionFactory _dbConnectionFactory;
        private readonly ICacheService _cacheService;

        public DapperQueryBuilder(IDapperDbConnectionFactory dbConnectionFactory, ICacheService cacheService)
        {
            _dbConnectionFactory = dbConnectionFactory;
            _cacheService = cacheService;
        }

        #region Schema Metadata Methods
        private async Task<string?> GetPrimaryKeyColumnAsync(string tableName)
        {
            using var connection = _dbConnectionFactory.GetInstance();

            var sql = @"
            SELECT COL_NAME(ic.object_id, ic.column_id) AS PrimaryKeyColumn
            FROM sys.indexes AS i
            INNER JOIN sys.index_columns AS ic ON i.object_id = ic.object_id AND i.index_id = ic.index_id
            INNER JOIN sys.tables AS t ON i.object_id = t.object_id
            WHERE i.is_primary_key = 1 AND t.name = @TableName";

            try
            {
                return await connection.QueryFirstOrDefaultAsync<string>(sql, new { TableName = tableName });
            }
            catch (Exception ex)
            {
                throw new SqlExecutionException(sql, new { TableName = tableName }, ex);
            }
        }

        private async Task<IEnumerable<ForeignKeyRelation>> GetForeignKeyRelationsAsync(string tableName)
        {
            using var connection = _dbConnectionFactory.GetInstance();

            var sql = @"
            SELECT 
                fk.name AS ForeignKeyName,
                OBJECT_NAME(fk.referenced_object_id) AS ReferencedTable,
                COL_NAME(fkc.parent_object_id, fkc.parent_column_id) AS ForeignKeyColumn,
                COL_NAME(fkc.referenced_object_id, fkc.referenced_column_id) AS ReferencedColumn
            FROM 
                sys.foreign_keys fk
            INNER JOIN 
                sys.foreign_key_columns fkc ON fk.object_id = fkc.constraint_object_id
            WHERE 
                OBJECT_NAME(fk.parent_object_id) = @TableName";

            try
            {
                return await connection.QueryAsync<ForeignKeyRelation>(sql, new { TableName = tableName });
            }
            catch (Exception ex)
            {
                throw new SqlExecutionException(sql, new { TableName = tableName }, ex);
            }
        }
        #endregion

        #region Insertion & Updation



        public async Task<Dictionary<string, List<int>>> ExecuteCompositeOperationAsync(QueryBuilderCompositeOperationRequest request)
        {
            using var connection = _dbConnectionFactory.GetInstance();
            using var transaction = connection.BeginTransaction();

            try
            {
                var insertedIdsByTable = new Dictionary<string, List<int>>();
                if (request.Inserts?.Any() == true)
                {
                    foreach (var insert in request.Inserts)
                    {
                        insert.Data = insert.Data.ToDictionary(
                           kvp => kvp.Key,
                           kvp => kvp.Value is JsonElement element ? ConvertJsonElement(element) : kvp.Value
                        );
                        insert.Data = ResolveForeignKeyPlaceholdersAsync(insert.Data, insertedIdsByTable);

                        var newId = await InsertAsync(insert.TableName, insert.Data, connection, transaction);

                        if (!insertedIdsByTable.ContainsKey(insert.TableName))
                            insertedIdsByTable[insert.TableName] = new List<int>();
                        insertedIdsByTable[insert.TableName].Add(newId);
                    }
                }
                if (request.Upserts?.Any() == true)
                {
                    foreach (var upsert in request.Upserts)
                    {
                        upsert.Data = upsert.Data.ToDictionary(
                            kvp => kvp.Key,
                            kvp => kvp.Value is JsonElement element ? ConvertJsonElement(element) : kvp.Value
                        );
                        upsert.Filters = upsert.Filters.ToDictionary(
                            kvp => kvp.Key,
                            kvp => kvp.Value is JsonElement element ? ConvertJsonElement(element) : kvp.Value
                        );
                        upsert.Data = ResolveForeignKeyPlaceholdersAsync(upsert.Data, insertedIdsByTable);
                        upsert.Filters = ResolveForeignKeyPlaceholdersAsync(upsert.Filters, insertedIdsByTable);
                        await UpsertAsync(upsert.TableName, upsert.Data, upsert.Filters, connection, transaction);
                    }
                }
                transaction.Commit();
                return insertedIdsByTable;
            }
            catch (Exception ex)
            {
                transaction.Rollback();
                throw;
            }
        }

        private Dictionary<string, object> ResolveForeignKeyPlaceholdersAsync(Dictionary<string, object> data, Dictionary<string, List<int>> insertedIdsByTable)
        {
            var keysToReplace = data
               .Where(kvp => kvp.Value != null ? (kvp.Value.ToString().StartsWith("{") && kvp.Value.ToString().EndsWith("}")) : false)
               .ToList();

            foreach (var kvp in keysToReplace)
            {
                var placeholder = kvp.Value.ToString()?.Trim('{', '}') ?? "";

                if (placeholder.Contains('['))
                {
                    var tableName = placeholder.Substring(0, placeholder.IndexOf('['));
                    var indexStr = placeholder.Substring(placeholder.IndexOf('[') + 1, placeholder.IndexOf(']') - placeholder.IndexOf('[') - 1);

                    if (int.TryParse(indexStr, out var index) &&
                        insertedIdsByTable.TryGetValue(tableName, out var idList) &&
                        idList.Count > index)
                    {
                        data[kvp.Key] = idList[index];
                    }
                    else
                    {
                        throw new InvalidOperationException($"Missing referenced ID for placeholder '{kvp.Value}'");
                    }
                }
                else
                {
                    if (insertedIdsByTable.TryGetValue(placeholder, out var idList) && idList.Any())
                    {
                        data[kvp.Key] = idList.Last();
                    }
                    else
                    {
                        throw new InvalidOperationException($"Missing referenced ID for placeholder '{kvp.Value}'");
                    }
                }
            }
            return data;
        }

        private async Task<int> InsertAsync(string table, Dictionary<string, object> data, IDbConnection conn, IDbTransaction tx)
        {
            var columnNames = string.Join(", ", data.Keys.Select(k => $"[{k}]").ToList());
            var paramNames = string.Join(", ", data.Keys.Select(k => $"@{k}").ToList());
            var sql = $"INSERT INTO [{table}] ({columnNames}) VALUES ({paramNames}); SELECT CAST(SCOPE_IDENTITY() AS INT);";
            try
            {
                return await conn.ExecuteScalarAsync<int>(sql, data, tx);
            }
            catch (Exception ex)
            {
                throw new SqlExecutionException(sql, data, ex);
            }
        }

        private async Task UpdateMultipleAsync(IEnumerable<QueryBuilderUpdateRequest> updates, IDbConnection conn, IDbTransaction tx)
        {
            foreach (var update in updates)
            {
                update.Data = update.Data.ToDictionary(
                    kvp => kvp.Key,
                    kvp => kvp.Value is JsonElement element ? ConvertJsonElement(element) : kvp.Value
                );

                update.Filters = update.Filters.ToDictionary(
                    kvp => kvp.Key,
                    kvp => kvp.Value is JsonElement element ? ConvertJsonElement(element) : kvp.Value
                );

                var setClause = string.Join(", ", update.Data.Select(kvp => $"[{kvp.Key}] = @{kvp.Key}"));
                var whereClause = string.Join(" AND ", update.Filters.Select(kvp => $"[{kvp.Key}] = @w_{kvp.Key}"));
                var parameters = new DynamicParameters();
                foreach (var kvp in update.Data) parameters.Add($"@{kvp.Key}", kvp.Value);
                foreach (var kvp in update.Filters) parameters.Add($"@w_{kvp.Key}", kvp.Value);

                var sql = $"UPDATE [{update.TableName}] SET {setClause} WHERE {whereClause}";
                try
                {
                    await conn.ExecuteAsync(sql, parameters, tx);
                }
                catch (Exception ex)
                {
                    throw new SqlExecutionException(sql, parameters, ex);
                }
            }
        }

        private async Task UpsertAsync(string table, Dictionary<string, object> data, Dictionary<string, object> filters, IDbConnection conn, IDbTransaction tx)
        {
            var whereClause = string.Join(" AND ", filters.Select(kvp => $"[{kvp.Key}] = @f_{kvp.Key}"));
            var existsSql = $"SELECT COUNT(1) FROM [{table}] WHERE {whereClause}";

            var parameters = new DynamicParameters();
            foreach (var kvp in filters) parameters.Add($"@f_{kvp.Key}", kvp.Value);

            try
            {
                var exists = await conn.ExecuteScalarAsync<int>(existsSql, parameters, tx);
                if (exists > 0)
                {
                    var updateReq = new QueryBuilderUpdateRequest
                    {
                        TableName = table,
                        Data = data,
                        Filters = filters
                    };
                    await UpdateMultipleAsync(new[] { updateReq }, conn, tx);
                }
                else
                {
                    foreach (var kvp in filters) data[kvp.Key] = kvp.Value;
                    await InsertAsync(table, data, conn, tx);
                }
            }
            catch (Exception ex)
            {
                throw new SqlExecutionException(existsSql, parameters, ex);
            }
        }

        #endregion

        #region Data Listing Methods

        public async Task<PagedList<dynamic>> GetGridDataAsync(QueryBuilderDataListerRequest request)
        {
            try
            {
                var validationErrors = ValidateQueryBuilderDataListerRequest(request);
                if (validationErrors.Any())
                {
                    return new PagedList<dynamic>();
                }

                var autoJoins = await GetAutoJoins(request.TableName, request.Joins, request.SelectColumns);
                var allJoins = request.Joins != null
                    ? request.Joins.Union(autoJoins).ToList()
                    : autoJoins;

                var (baseSql, parameters) = BuildBaseSqlWithJoins(request.TableName, allJoins, request.SelectColumns);
                var whereClause = BuildWhereClause(request.Filters, ref parameters);
                if (!string.IsNullOrEmpty(whereClause))
                {
                    baseSql += $" WHERE {whereClause}";
                }
                var countSql = $"SELECT COUNT(1) FROM ({baseSql}) AS TotalCountQuery";

                using var connection = _dbConnectionFactory.GetInstance();
                int totalCount;
                try
                {
                    totalCount = await connection.ExecuteScalarAsync<int>(countSql, parameters);
                }
                catch (Exception ex)
                {
                    throw new SqlExecutionException(countSql, parameters, ex);
                }
                var dataSql = baseSql;
                dataSql = ApplySorting(dataSql, request.Sort, request.SortDir, request.TableName);
                dataSql += $" OFFSET {(request.PageNumber - 1) * request.PageSize} ROWS FETCH NEXT {request.PageSize} ROWS ONLY";
                List<dynamic> data;
                try
                {
                    data = (await connection.QueryAsync<dynamic>(dataSql, parameters)).ToList();
                }
                catch (Exception ex)
                {
                    throw new SqlExecutionException(dataSql, parameters, ex);
                }
                var pagedList = PagedList<dynamic>.Create(request.PageSize, request.PageNumber, totalCount, data);
                return pagedList;
            }
            catch (Exception)
            {
                throw;
            }
        }

        public async Task<List<QueryBuilderDropdownItem>> GetDropdownDataAsync(QueryBuilderDropdownListerRequest request)
        {
            try
            {
                var validationErrors = ValidateQueryBuilderDropdownListerRequest(request);
                if (validationErrors.Any())
                {
                    return new List<QueryBuilderDropdownItem>();
                }

                var primaryKey = await GetPrimaryKeyColumnAsync(request.TableName);
                if (string.IsNullOrEmpty(primaryKey))
                {
                    return new List<QueryBuilderDropdownItem>();
                }

                var autoJoins = await GetAutoJoins(request.TableName, request.Joins);
                var allJoins = request.Joins != null
                    ? request.Joins.Union(autoJoins).ToList()
                    : autoJoins;

                var (baseSql, parameters) = BuildBaseSqlWithJoins(request.TableName, allJoins, request.SelectColumns);
                var sql = $"SELECT {EscapeIdentifier(request.TableName)}.{EscapeIdentifier(primaryKey)} AS Value, " +
                          $"{EscapeIdentifier(request.TableName)}.{EscapeIdentifier(request.ColumnNameToDisplay)} AS Text " +
                          $"FROM ({baseSql}) AS {EscapeIdentifier(request.TableName)}";

                var whereClause = BuildWhereClause(request.Filters, ref parameters);
                if (!string.IsNullOrEmpty(whereClause))
                {
                    sql += $" WHERE {whereClause}";
                }
                sql = ApplySorting(sql, request.Sort, request.SortDir, request.TableName);

                if (request.PageSize > 0)
                {
                    sql += $" OFFSET {(request.PageNumber - 1) * request.PageSize} ROWS FETCH NEXT {request.PageSize} ROWS ONLY";
                }

                using var connection = _dbConnectionFactory.GetInstance();
                try
                {
                    var data = (await connection.QueryAsync<QueryBuilderDropdownItem>(sql, parameters)).ToList();
                    return data;
                }
                catch (Exception ex)
                {
                    throw new SqlExecutionException(sql, parameters, ex);
                }
            }
            catch (Exception)
            {
                throw;
            }
        }

        public async Task<dynamic?> GetByIdAsync(string tableName, object id, QueryBuilderPaginationParameters parameters = null)
        {

            var primaryKey = await GetPrimaryKeyColumnAsync(tableName);
            if (string.IsNullOrEmpty(primaryKey))
            {
                throw new InvalidOperationException($"Primary key not found for table {tableName}");
            }
            var autoJoins = await GetAutoJoins(tableName, parameters.Joins, parameters.SelectColumns);
            var allJoins = parameters.Joins != null
            ? parameters.Joins.Union(autoJoins).ToList()
            : autoJoins;
            var (baseSql, sqlParams) = BuildBaseSqlWithJoins(tableName, allJoins, parameters.SelectColumns);

            var sql = $"{baseSql} WHERE {EscapeIdentifier(tableName)}.{EscapeIdentifier(primaryKey)} = @id";
            sqlParams.Add("id", id);

            if (parameters?.Filters != null && parameters.Filters.Any())
            {
                var whereClause = BuildWhereClause(parameters.Filters, ref sqlParams);
                sql += $" AND {whereClause}";
            }
            using var connection = _dbConnectionFactory.GetInstance();
            try
            {
                return await connection.QueryFirstOrDefaultAsync<dynamic>(sql, sqlParams);
            }
            catch (Exception ex)
            {
                throw new SqlExecutionException(sql, sqlParams, ex);
            }
        }

        public async Task<IEnumerable<dynamic>> GetAllAsync(string tableName, QueryBuilderPaginationParameters parameters = null)
        {
            var autoJoins = await GetAutoJoins(tableName, parameters.Joins, parameters.SelectColumns);
            var allJoins = parameters.Joins != null ? parameters.Joins.Union(autoJoins).ToList() : autoJoins;
            var (baseSql, sqlParams) = BuildBaseSqlWithJoins(tableName, allJoins, parameters.SelectColumns);
            var sql = baseSql;

            if (parameters?.Filters != null && parameters.Filters.Any())
            {
                var whereClause = BuildWhereClause(parameters.Filters, ref sqlParams);
                sql += $" WHERE {whereClause}";
            }

            if (!string.IsNullOrEmpty(parameters?.SortColumn))
            {
                sql += $" ORDER BY {EscapeIdentifier(parameters.SortColumn)} {ValidateSortDirection(parameters.SortDirection)}";
            }
            else
            {
                var primaryKey = await GetPrimaryKeyColumnAsync(tableName);
                if (!string.IsNullOrEmpty(primaryKey))
                {
                    sql += $" ORDER BY {EscapeIdentifier(tableName)}.{EscapeIdentifier(primaryKey)}";
                }
            }
            using var connection = _dbConnectionFactory.GetInstance();
            try
            {
                return await connection.QueryAsync<dynamic>(sql, sqlParams);
            }
            catch (Exception ex)
            {
                throw new SqlExecutionException(sql, sqlParams, ex);
            }
        }

        #endregion

        #region SQL Building Methods

        private async Task<List<QueryBuilderTableJoinModel>> GetAutoJoins(string tableName, List<QueryBuilderTableJoinModel>? explicitJoins = null, string? selectColumns = null)
        {
            var columnsClause = string.IsNullOrWhiteSpace(selectColumns)
               ? $"{EscapeIdentifier(tableName)}.*"
               : selectColumns;

            var autoJoins = new List<QueryBuilderTableJoinModel>();
            var foreignKeys = await GetForeignKeyRelationsAsync(tableName);

            foreach (var fk in foreignKeys)
            {
                if (explicitJoins != null && explicitJoins.Any(j =>
                    j.Table.Equals(fk.ReferencedTable, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                //if (await IsOneToOneRelationship(tableName, fk.ForeignKeyColumn))
                if (columnsClause.Contains(fk.ReferencedTable + "."))
                {
                    autoJoins.Add(new QueryBuilderTableJoinModel
                    {
                        Table = fk.ReferencedTable,
                        JoinType = "LEFT",
                        OnClause = $"{EscapeIdentifier(tableName)}.{EscapeIdentifier(fk.ForeignKeyColumn)} = {EscapeIdentifier(fk.ReferencedTable)}.{EscapeIdentifier(fk.ReferencedColumn)}"
                    });
                }
            }

            return autoJoins;
        }

        private (string sql, DynamicParameters parameters) BuildBaseSqlWithJoins(string tableName, List<QueryBuilderTableJoinModel>? joins, string? selectColumns = null)
        {
            var parameters = new DynamicParameters();
            var columnsClause = string.IsNullOrWhiteSpace(selectColumns)
                ? $"{EscapeIdentifier(tableName)}.*"
                : string.Join(", ", selectColumns
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(col =>
                    {
                        // Handle "Users.Id AS UserId" or "Users.Id UserId"
                        var parts = Regex.Split(col, @"\s+(?i:AS)?\s+", RegexOptions.IgnoreCase);
                        if (parts.Length == 2)
                        {
                            var column = EscapeIdentifier(parts[0]);
                            var alias = EscapeIdentifier(parts[1]);
                            return $"{column} AS {alias}";
                        }
                        else
                        {
                            return EscapeIdentifier(col);
                        }
                    }));

            var sql = $"SELECT {columnsClause} FROM {EscapeIdentifier(tableName)}";
            if (joins != null && joins.Any())
            {
                foreach (var join in joins)
                {
                    var allowedJoinTypes = new[] { "INNER", "LEFT", "RIGHT", "FULL", "CROSS" };
                    var joinType = allowedJoinTypes.Contains(join.JoinType?.ToUpper())
                        ? join.JoinType?.ToUpper()
                        : "INNER";
                    var joinTable = EscapeIdentifier(join.Table);
                    var onClause = SanitizeOnClause(join.OnClause);
                    sql += $" {joinType} JOIN {joinTable} ON {onClause}";
                }
            }

            return (sql, parameters);
        }

        private string SanitizeOnClause(string rawOnClause)
        {
            // Only allow patterns like: Table1.Col1 = Table2.Col2 (no literals, no functions)
            var allowedPattern = new Regex(@"^[\w]+\.[\w]+\s*=\s*[\w]+\.[\w]+$", RegexOptions.IgnoreCase);
            if (!allowedPattern.IsMatch(rawOnClause))
                throw new ArgumentException($"Unsafe ON clause detected: {rawOnClause}");

            // Split both sides and escape
            var parts = rawOnClause.Split('=', 2, StringSplitOptions.TrimEntries);
            var left = EscapeIdentifier(parts[0]);
            var right = EscapeIdentifier(parts[1]);

            return $"{left} = {right}";
        }

        private string ApplySorting(string sql, string? sortColumn, string? sortDirection, string defaultTable)
        {
            if (!string.IsNullOrEmpty(sortColumn))
            {
                if (!sortColumn.Contains('.'))
                {
                    sortColumn = $"{EscapeIdentifier(defaultTable)}.{EscapeIdentifier(sortColumn)}";
                }
                sql += $" ORDER BY {sortColumn} {ValidateSortDirection(sortDirection ?? "DESC")}";
            }
            else
            {
                var primaryKey = GetPrimaryKeyColumnAsync(defaultTable).GetAwaiter().GetResult();
                if (!string.IsNullOrEmpty(primaryKey))
                {
                    sql += $" ORDER BY {EscapeIdentifier(defaultTable)}.{EscapeIdentifier(primaryKey)}";
                }
            }

            return sql;
        }

        // Backward-compatible overload for existing methods
        private string BuildWhereClause(List<QueryBuilderPageFilterModel>? filters, ref DynamicParameters parameters)
        {
            var dummyCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // allow all
            var dummyTable = "Unknown"; // fallback for error messages
            return BuildWhereClause(filters, ref parameters, dummyCols, dummyTable);
        }

        private string BuildWhereClause(List<QueryBuilderPageFilterModel>? filters, ref DynamicParameters parameters, HashSet<string> validColumns, string tableName)
        {
            var whereClause = new StringBuilder();
            var paramIndex = 0;

            if (filters != null && filters.Any())
            {
                foreach (var filter in filters)
                {
                    if (!validColumns.Contains(filter.Field))
                        throw new ArgumentException($"Invalid column '{filter.Field}' in filter for table '{tableName}'");

                    var processedFilter = ProcessFilterOperator(filter);

                    if (processedFilter.Operator == "IS NULL" || processedFilter.Operator == "IS NOT NULL")
                    {
                        whereClause.Append($" {(paramIndex == 0 ? "" : filter.Operation ?? "AND")} {EscapeIdentifier(filter.Field)} {processedFilter.Operator}");
                    }
                    else if (processedFilter.Operator == "IN" || processedFilter.Operator == "NOT IN")
                    {
                        var inValues = processedFilter.Value?.ToString()?.Split(',') ?? Array.Empty<string>();
                        var paramNames = new List<string>();
                        for (int i = 0; i < inValues.Length; i++)
                        {
                            var inParamName = $"{filter.Field.Replace(".", "_")}_{paramIndex}_{i}";
                            paramNames.Add($"@{inParamName}");
                            parameters.Add(inParamName, inValues[i]);
                        }
                        whereClause.Append($" {(paramIndex == 0 ? "" : filter.Operation ?? "AND")} {EscapeIdentifier(filter.Field)} {processedFilter.Operator} ({string.Join(",", paramNames)})");
                    }
                    else if (processedFilter.Operator.Contains("IS NOT NULL AND") || processedFilter.Operator.Contains("IS NULL AND"))
                    {
                        var parts = processedFilter.Operator.Split(new[] { " AND " }, StringSplitOptions.RemoveEmptyEntries);
                        whereClause.Append($" {(paramIndex == 0 ? "" : filter.Operation ?? "AND")} ({EscapeIdentifier(filter.Field)} {parts[0]} AND {EscapeIdentifier(filter.Field)} {parts[1]} '')");
                    }
                    else
                    {
                        var paramName = $"{filter.Field.Replace(".", "_")}_{paramIndex}";
                        whereClause.Append($" {(paramIndex == 0 ? "" : filter.Operation ?? "AND")} {EscapeIdentifier(filter.Field)} {processedFilter.Operator} @{paramName}");

                        if (filter.TryConvertType != null)
                        {
                            parameters.Add(paramName, $"{filter.Value}", dbType: GetDbType(filter.TryConvertType));
                        }
                        else
                        {
                            parameters.Add(paramName, processedFilter.Value);
                        }
                    }

                    paramIndex++;
                }
            }

            return whereClause.ToString();
        }


        private QueryBuilderPageFilterModel ProcessFilterOperator(QueryBuilderPageFilterModel filter)
        {
            var processedFilter = new QueryBuilderPageFilterModel
            {
                Field = filter.Field,
                Operation = filter.Operation,
                TryConvertType = filter.TryConvertType,
                Value = filter.Value
            };

            switch (filter.Operator.ToLower())
            {
                case "contains":
                    processedFilter.Operator = "LIKE";
                    processedFilter.Value = $"%{Uri.UnescapeDataString(filter.Value?.ToString() ?? "")}%";
                    break;

                case "equals":
                    processedFilter.Operator = "=";
                    processedFilter.Value = Uri.UnescapeDataString(filter.Value?.ToString() ?? "");
                    break;

                case "startswith":
                    processedFilter.Operator = "LIKE";
                    processedFilter.Value = $"{Uri.UnescapeDataString(filter.Value?.ToString() ?? "")}%";
                    break;

                case "endswith":
                    processedFilter.Operator = "LIKE";
                    processedFilter.Value = $"%{Uri.UnescapeDataString(filter.Value?.ToString() ?? "")}";
                    break;

                case "isempty":
                    processedFilter.Operator = " = ";
                    processedFilter.Value = "";
                    break;

                case "isnotempty":
                    processedFilter.Operator = "<>";
                    processedFilter.Value = "";
                    break;

                case "isnotnullorempty":
                    processedFilter.Operator = "IS NOT NULL AND <>";
                    break;

                case "isnullorempty":
                    processedFilter.Operator = "IS NULL AND <>";
                    break;

                case "isnull":
                    processedFilter.Operator = "IS NULL";
                    processedFilter.Value = null;
                    break;

                case "isanyof":
                    processedFilter.Operator = "IN";
                    processedFilter.Value = Uri.UnescapeDataString(filter.Value?.ToString() ?? "");
                    break;

                case "isnotanyof":
                    processedFilter.Operator = "NOT IN";
                    processedFilter.Value = Uri.UnescapeDataString(filter.Value?.ToString() ?? "");
                    break;

                case "greaterorequal":
                    processedFilter.Operator = ">=";
                    processedFilter.Value = Uri.UnescapeDataString(filter.Value?.ToString() ?? "");
                    break;

                case "lessorequal":
                    processedFilter.Operator = "<=";
                    processedFilter.Value = Uri.UnescapeDataString(filter.Value?.ToString() ?? "");
                    break;

                case "greater":
                    processedFilter.Operator = ">";
                    processedFilter.Value = Uri.UnescapeDataString(filter.Value?.ToString() ?? "");
                    break;

                case "less":
                    processedFilter.Operator = "<";
                    processedFilter.Value = Uri.UnescapeDataString(filter.Value?.ToString() ?? "");
                    break;

                default:
                    processedFilter.Operator = filter.Operator;
                    break;
            }

            return processedFilter;
        }

        private DbType? GetDbType(string typeName)
        {
            if (string.IsNullOrWhiteSpace(typeName))
                return null;

            return typeName.ToLower() switch
            {
                "int" => DbType.Int32,
                "bigint" => DbType.Int64,
                "bit" => DbType.Boolean,
                "datetime" => DbType.DateTime,
                "decimal" => DbType.Decimal,
                "float" => DbType.Double,
                "uniqueidentifier" => DbType.Guid,
                "varchar" => DbType.String,
                "nvarchar" => DbType.String,
                _ => null
            };
        }

        private string ValidateSortDirection(string sortDirection)
        {
            return sortDirection?.Equals("DESC", StringComparison.OrdinalIgnoreCase) == true ? "DESC" : "ASC";
        }
        #endregion

        #region Helper Methods
        private object ConvertJsonElement(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.String:
                    var str = element.GetString();
                    if (Guid.TryParse(str, out var guid)) return guid;
                    if (DateTime.TryParse(str, out var date)) return date;
                    return str!;

                case JsonValueKind.Number:
                    if (element.TryGetInt32(out var i)) return i;
                    if (element.TryGetInt64(out var l)) return l;
                    if (element.TryGetDecimal(out var d)) return d;
                    if (element.TryGetDouble(out var dbl)) return dbl;
                    return element.GetDouble();

                case JsonValueKind.True:
                case JsonValueKind.False:
                    return element.GetBoolean();

                case JsonValueKind.Null:
                case JsonValueKind.Undefined:
                    return null!;

                case JsonValueKind.Object:
                case JsonValueKind.Array:
                    var doc = JsonDocument.Parse(element.GetRawText());
                    var obj = JsonConvert.DeserializeObject(doc.RootElement.GetRawText());
                    return JsonConvert.SerializeObject(obj);

                default:
                    return element.ToString();
            }
        }
        
        private Dictionary<string, string[]> ValidateQueryBuilderDataListerRequest(QueryBuilderDataListerRequest request)
        {
            var errors = new Dictionary<string, string[]>();

            if (string.IsNullOrWhiteSpace(request.TableName))
            {
                errors.Add(nameof(request.TableName), new[] { "Table name is required" });
            }

            if (request.PageNumber < 1)
            {
                errors.Add(nameof(request.PageNumber), new[] { "Page number must be greater than 0" });
            }

            if (request.PageSize < 1)
            {
                errors.Add(nameof(request.PageSize), new[] { "Page size must be greater than 0" });
            }

            return errors;
        }
        
        private Dictionary<string, string[]> ValidateQueryBuilderDropdownListerRequest(QueryBuilderDropdownListerRequest request)
        {
            var errors = ValidateQueryBuilderDataListerRequest(request);

            if (string.IsNullOrWhiteSpace(request.ColumnNameToDisplay))
            {
                errors.Add(nameof(request.ColumnNameToDisplay), new[] { "Display column name is required" });
            }

            return errors;
        }
        
        private string EscapeIdentifier(string identifier)
        {
            if (identifier.Trim() == "*")
                return "*";

            if (identifier.Contains('.'))
            {
                var parts = identifier.Split('.');
                return string.Join(".", parts.Select(part =>
                    part.Trim() == "*" ? "*" : $"[{part.Replace("]", "]]")}]"));
            }

            return $"[{identifier.Replace("]", "]]")}]";
        }
        #endregion


        public async Task<APIResponseModel<List<dynamic>>> RunDynamicReportAsync(DynamicReportRequest request)
        {
            try
            {
                using var connection = _dbConnectionFactory.GetInstance();

                var schemaCols = await GetTableSchemaAsync(request.TableName);
                var validCols = schemaCols.Select(c => c.ColumnName).ToHashSet(StringComparer.OrdinalIgnoreCase);

                var selectParts = new List<string>();
                if (request.Distinct) selectParts.Add("DISTINCT");
                if (request.Top.HasValue) selectParts.Insert(0, $"TOP {request.Top.Value}");

                if (request.SelectColumns?.Any() == true)
                {
                    foreach (var col in request.SelectColumns)
                    {
                        if (!validCols.Contains(col.ColumnName)) continue;
                        string alias = string.IsNullOrWhiteSpace(col.Alias) ? col.ColumnName : col.Alias;

                        if (!string.IsNullOrWhiteSpace(col.AggregateFunction))
                            selectParts.Add($"{col.AggregateFunction.ToUpper()}([{col.ColumnName}]) AS [{alias}]");
                        else if (!string.IsNullOrWhiteSpace(col.CaseCondition))
                            selectParts.Add($"(CASE {col.CaseCondition} END) AS [{alias}]");
                        else
                            selectParts.Add($"[{col.ColumnName}]");
                    }
                }

                if (request.Partitioning != null)
                {
                    var alias = string.IsNullOrWhiteSpace(request.Partitioning.Alias) ? "RowNum" : request.Partitioning.Alias;
                    selectParts.Add($"ROW_NUMBER() OVER (PARTITION BY {request.Partitioning.PartitionBy} ORDER BY {request.Partitioning.OrderBy}) AS [{alias}]");
                }

                var selectClause = selectParts.Any() ? string.Join(", ", selectParts) : "*";

                var autoJoins = await GetAutoJoins(request.TableName, request.Joins, string.Join(",", request.SelectColumns?.Select(c => c.ColumnName) ?? []));
                var allJoins = request.Joins?.Union(autoJoins).ToList() ?? autoJoins;
                var (baseSql, sqlParams) = BuildBaseSqlWithJoins(request.TableName, allJoins, selectClause);

                var sqlBuilder = new StringBuilder();

                if (request.CteDefinitions?.Any() == true)
                {
                    var validatedCtes = new List<string>();
                    foreach (var cte in request.CteDefinitions)
                    {
                        ValidateSqlFragment(cte.Definition, $"CTE '{cte.Name}'");
                        validatedCtes.Add($"{cte.Name} AS ({cte.Definition})");
                    }
                    sqlBuilder.AppendLine("WITH " + string.Join(",", validatedCtes));
                }

                sqlBuilder.AppendLine(baseSql);

                if (request.CrossApplies?.Any() == true)
                {
                    foreach (var apply in request.CrossApplies)
                    {
                        ValidateSqlFragment(apply.Subquery, $"CROSS APPLY '{apply.Alias}'");
                        sqlBuilder.AppendLine($"CROSS APPLY ({apply.Subquery}) AS {apply.Alias}");
                    }
                }

                if (request.Filters?.Any() == true)
                {
                    var whereClause = BuildWhereClause(request.Filters, ref sqlParams, validCols, request.TableName);
                    if (!string.IsNullOrWhiteSpace(whereClause))
                        sqlBuilder.AppendLine($"WHERE {whereClause}");
                }

                if (request.GroupBy?.Any() == true)
                {
                    var groupCols = request.GroupBy.Where(validCols.Contains).Select(g => $"[{g}]");
                    if (groupCols.Any())
                        sqlBuilder.AppendLine($"GROUP BY {string.Join(", ", groupCols)}");
                }

                if (!string.IsNullOrWhiteSpace(request.HavingCondition))
                    sqlBuilder.AppendLine($"HAVING {request.HavingCondition}");

                var sql = ApplySorting(sqlBuilder.ToString(), request.OrderBy, request.OrderDirection, request.TableName);

                if (request.PageNumber.HasValue && request.PageSize.HasValue && request.PageSize > 0)
                {
                    sql += $" OFFSET {(request.PageNumber.Value - 1) * request.PageSize.Value} ROWS FETCH NEXT {request.PageSize.Value} ROWS ONLY";
                }

                var result = (await connection.QueryAsync<dynamic>(sql, sqlParams)).ToList();
                return new APIResponseModel<List<dynamic>>(result);
            }
            catch (Exception ex)
            {
                throw ex;
            }
            return new APIResponseModel<List<dynamic>>(new List<dynamic>());
        }
        private DynamicReportRequest BuildReportRequestFromHeaders(HttpRequest request)
        {
            var reportRequest = new DynamicReportRequest();

            if (request.Headers.TryGetValue("X-Table-Name", out var tableName))
                reportRequest.TableName = tableName.ToString();

            if (request.Headers.TryGetValue("X-Page-Number", out var pageNumber) && int.TryParse(pageNumber, out var pn))
                reportRequest.PageNumber = pn;

            if (request.Headers.TryGetValue("X-Page-Size", out var pageSize) && int.TryParse(pageSize, out var ps))
                reportRequest.PageSize = ps;

            if (request.Headers.TryGetValue("X-Sort-Column", out var sortCol))
                reportRequest.OrderBy = sortCol.ToString();

            if (request.Headers.TryGetValue("X-Sort-Direction", out var sortDir))
                reportRequest.OrderDirection = sortDir.ToString();

            if (request.Headers.TryGetValue("X-Select-Columns", out var selectCols))
            {
                try { reportRequest.SelectColumns = JsonConvert.DeserializeObject<List<ReportColumnModel>>(selectCols); }
                catch { reportRequest.SelectColumns = new(); }
            }

            if (request.Headers.TryGetValue("X-Filters", out var filters))
            {
                try { reportRequest.Filters = JsonConvert.DeserializeObject<List<QueryBuilderPageFilterModel>>(filters); }
                catch { reportRequest.Filters = new(); }
            }

            if (request.Headers.TryGetValue("X-Joins", out var joins))
            {
                try { reportRequest.Joins = JsonConvert.DeserializeObject<List<QueryBuilderTableJoinModel>>(joins); }
                catch { reportRequest.Joins = new(); }
            }

            if (request.Headers.TryGetValue("X-Cross-Applies", out var applies))
            {
                try { reportRequest.CrossApplies = JsonConvert.DeserializeObject<List<CrossApplyModel>>(applies); }
                catch { reportRequest.CrossApplies = new(); }
            }

            if (request.Headers.TryGetValue("X-CTEs", out var ctes))
            {
                try { reportRequest.CteDefinitions = JsonConvert.DeserializeObject<List<CommonTableExpressionModel>>(ctes); }
                catch { reportRequest.CteDefinitions = new(); }
            }

            if (request.Headers.TryGetValue("X-Group-By", out var groupByRaw))
                reportRequest.GroupBy = groupByRaw.ToString().Split(',').Select(x => x.Trim()).ToList();

            if (request.Headers.TryGetValue("X-Having", out var having))
                reportRequest.HavingCondition = having;

            if (request.Headers.TryGetValue("X-Distinct", out var distinct) && bool.TryParse(distinct, out var isDistinct))
                reportRequest.Distinct = isDistinct;

            if (request.Headers.TryGetValue("X-Top", out var top) && int.TryParse(top, out var topVal))
                reportRequest.Top = topVal;

            if (request.Headers.TryGetValue("X-Partitioning", out var partitioning))
            {
                try { reportRequest.Partitioning = JsonConvert.DeserializeObject<PartitioningModel>(partitioning); }
                catch { reportRequest.Partitioning = null; }
            }

            return reportRequest;
        }

        private void ValidateSqlFragment(string fragment, string context)
        {
            if (fragment.Contains("--") || fragment.Contains(";") ||
                fragment.Contains("DROP", StringComparison.OrdinalIgnoreCase) ||
                fragment.Contains("INSERT", StringComparison.OrdinalIgnoreCase) ||
                fragment.Contains("UPDATE", StringComparison.OrdinalIgnoreCase) ||
                fragment.Contains("DELETE", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"Potential SQL injection detected in {context}: {fragment}");
            }
        }


        private async Task<List<ColumnSchema>> GetTableSchemaAsync(string tableName)
        {
            const string sql = @"
            SELECT 
                c.name AS ColumnName,
                t.name AS TableName,
                ty.name AS DataType,
                c.max_length AS MaxLength,
                c.is_nullable AS IsNullable,
                c.is_identity AS IsIdentity
            FROM sys.columns c
            INNER JOIN sys.tables t ON c.object_id = t.object_id
            INNER JOIN sys.types ty ON c.user_type_id = ty.user_type_id
            WHERE t.name = @TableName";

            using var connection = _dbConnectionFactory.GetInstance();
            return (await connection.QueryAsync<ColumnSchema>(sql, new { TableName = tableName })).ToList();
        }

    }

    #region Additional Model Classes

    public class ColumnSchema
    {
        public string ColumnName { get; set; }
        public string TableName { get; set; }
        public string DataType { get; set; }
        public int MaxLength { get; set; }
        public bool IsNullable { get; set; }
        public bool IsIdentity { get; set; }
    }
    public class ForeignKeyRelation
    {
        public string ForeignKeyName { get; set; }
        public string ReferencedTable { get; set; }
        public string ForeignKeyColumn { get; set; }
        public string ReferencedColumn { get; set; }
    }
    public class QueryBuilderDataListerRequest
    {
        public string TableName { get; set; } = string.Empty;
        public int PageNumber { get; set; } = 1;
        public int PageSize { get; set; } = 10;
        public string? Sort { get; set; }
        public string? SortDir { get; set; }
        public List<QueryBuilderPageFilterModel>? Filters { get; set; }
        public List<QueryBuilderTableJoinModel>? Joins { get; set; }
        public string? SelectColumns { get; set; }
    }
    public class QueryBuilderDropdownListerRequest : QueryBuilderDataListerRequest
    {
        public string ColumnNameToDisplay { get; set; }
    }
    public class QueryBuilderPageFilterModel
    {
        public string Field { get; set; }
        public object Value { get; set; }
        public string Operator { get; set; } = "=";
        public string? Operation { get; set; }
        public string? TryConvertType { get; set; }
    }
    public class QueryBuilderTableJoinModel
    {
        public string Table { get; set; }
        public string JoinType { get; set; } = "INNER";
        public string OnClause { get; set; }
    }
    public class QueryBuilderDropdownItem
    {
        public object Value { get; set; }
        public string Text { get; set; }
    }
    public class QueryBuilderPaginationParameters
    {
        public int PageNumber { get; set; } = 1;
        public int PageSize { get; set; } = 10;
        public string SortColumn { get; set; }
        public string SortDirection { get; set; } = "asc";
        public List<QueryBuilderPageFilterModel> Filters { get; set; } = new List<QueryBuilderPageFilterModel>();
        public List<QueryBuilderTableJoinModel> Joins { get; set; } = new List<QueryBuilderTableJoinModel>();
        public string SelectColumns { get; set; }
    }
    public class QueryBuilderUpdateRequest
    {
        public string TableName { get; set; } = default!;
        public Dictionary<string, object> Data { get; set; } = new();
        public Dictionary<string, object> Filters { get; set; } = new();
    }

    public class QueryBuilderInsertRequest
    {
        public string TableName { get; set; } = default!;
        public Dictionary<string, object> Data { get; set; } = new();
    }

    public class QueryBuilderCompositeOperationRequest
    {
        public List<QueryBuilderInsertRequest>? Inserts { get; set; }
        public List<QueryBuilderUpdateRequest>? Upserts { get; set; }
    }

















    public class DynamicReportRequest
    {
        public string TableName { get; set; }
        public List<ReportColumnModel>? SelectColumns { get; set; } = new();
        public List<QueryBuilderPageFilterModel>? Filters { get; set; } = new();
        public List<string>? GroupBy { get; set; } = new();
        public bool Distinct { get; set; } = false;
        public List<QueryBuilderTableJoinModel>? Joins { get; set; } = new();
        public List<CrossApplyModel>? CrossApplies { get; set; } = new();
        public List<CommonTableExpressionModel>? CteDefinitions { get; set; } = new();
        public string? HavingCondition { get; set; }
        public string? OrderBy { get; set; }
        public string? OrderDirection { get; set; } = "ASC";
        public int? Top { get; set; }
        public int? PageNumber { get; set; } = 1;
        public int? PageSize { get; set; } = 50;
        public PartitioningModel? Partitioning { get; set; }
    }

    public class ReportColumnModel
    {
        public string ColumnName { get; set; }
        public string? Alias { get; set; }
        public string? AggregateFunction { get; set; } // SUM, COUNT, etc.
        public string? CaseCondition { get; set; } // for CASE WHEN THEN
    }

    public class PageFilterModel
    {
        public string ColumnName { get; set; }
        public string Operator { get; set; } = "=";
        public object Value { get; set; }
    }


    public class CrossApplyModel
    {
        public string Subquery { get; set; }
        public string Alias { get; set; }
    }

    public class CommonTableExpressionModel
    {
        public string Name { get; set; }
        public string Definition { get; set; }
    }

    public class PartitioningModel
    {
        public string PartitionBy { get; set; }
        public string OrderBy { get; set; }
        public string Alias { get; set; } = "RowNum";
    }

    #endregion
}

