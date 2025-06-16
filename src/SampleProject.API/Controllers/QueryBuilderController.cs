using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;
using SampleProject.Infrastructure.Dapper;
using SampleProject.Infrastructure.EF.TenantDBEntities;
using SampleProject.Infrastructure.Exceptions;
using SampleProject.Shared.Models;
using SampleProject.Shared.Models.Misc;
using System;
using System.Collections.Generic;
using System.Data.Entity.Infrastructure;
using System.Dynamic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

[ApiController]
[Route("api/[controller]")]
public class QueryBuilderController : ControllerBase
{
    private readonly DapperQueryBuilder _repository;
    private readonly TenantContext _context;

    public QueryBuilderController(DapperQueryBuilder repository, TenantContext context)
    {
        _repository = repository;
        _context = context;
    }

    #region CRUD Operations

    protected IActionResult ApiResult(APIResponseModel result)
    {
        return Ok(result);
    }
    protected IActionResult ApiErrorResult(APIResponseModel result)
    {
        return BadRequest(result);
    }


    [HttpPost("composite-operation")]
    public async Task<IActionResult> ExecuteCompositeOperation([FromBody] QueryBuilderCompositeOperationRequest request)
    {
        try
        {
            var result = await _repository.ExecuteCompositeOperationAsync(request);
            var res = new APIResponseModel<dynamic>(result);
            res.OK();
            return ApiResult(res);
        }
        catch (SqlExecutionException ex)
        {
            var errorRes = new APIResponseModel<dynamic>(null);
            errorRes.AddErrorMessage($"SQL Error: {ex.Message}");
            errorRes.AddErrorMessage($"SQL: {ex.Sql}");
            errorRes.AddErrorMessage($"Params: {JsonConvert.SerializeObject(ex.Parameters)}");
            return ApiErrorResult(errorRes);
        }
        catch (Exception ex)
        {
            var errorRes = new APIResponseModel<dynamic>(null);
            errorRes.AddErrorMessage($"Error: {ex.Message}");
            return ApiErrorResult(errorRes);
        }
    }

    [HttpPost("add-tenant")]
    public async Task<IActionResult> CreateTenant([FromBody] Tenant request)
    {
        request.Id = Guid.NewGuid().ToString();
        request.IsActive = true;
        _context.Tenant.Add(request);
        await _context.SaveChangesAsync();

        var res = new APIResponseModel<dynamic>(request);
        res.OK();
        return ApiResult(res);
    }
    #endregion

    #region Data Retrieval Operations

    [HttpGet("get/{tableName}/{id}")]
    public async Task<IActionResult> GetById([FromRoute] string tableName, [FromRoute] int id)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(tableName))
            {
                var errorRes = new APIResponseModel<dynamic>(null);
                errorRes.AddErrorMessage("Table name is required");
                return ApiErrorResult(errorRes);
            }
            var request = GetQueryBuilderPaginationParameters();
            var result = await _repository.GetByIdAsync(tableName, id, request);
            var res = new APIResponseModel<dynamic>(result);
            res.OK();
            return ApiResult(res);
        }
        catch (SqlExecutionException ex)
        {
            var errorRes = new APIResponseModel<dynamic>(null);
            errorRes.AddErrorMessage($"SQL Error: {ex.Message}");
            errorRes.AddErrorMessage($"SQL: {ex.Sql}");
            errorRes.AddErrorMessage($"Params: {JsonConvert.SerializeObject(ex.Parameters)}");
            return ApiErrorResult(errorRes);
        }
        catch (Exception ex)
        {
            var errorRes = new APIResponseModel<dynamic>(null);
            errorRes.AddErrorMessage($"Error retrieving record: {ex.Message}");
            return ApiErrorResult(errorRes);
        }
    }

    [HttpGet("get-all/{tableName}")]
    public async Task<IActionResult> GetAll([FromRoute] string tableName)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(tableName))
            {
                var errorRes = new APIResponseModel<IEnumerable<dynamic>>(null);
                errorRes.AddErrorMessage("Table name is required");
                return ApiErrorResult(errorRes);
            }
            var request = GetQueryBuilderPaginationParameters();
            var result = await _repository.GetAllAsync(tableName, request);
            var res = new APIResponseModel<IEnumerable<dynamic>>(result);
            res.OK();
            return ApiResult(res);
        }
        catch (SqlExecutionException ex)
        {
            var errorRes = new APIResponseModel<IEnumerable<dynamic>>(null);
            errorRes.AddErrorMessage($"SQL Error: {ex.Message}");
            errorRes.AddErrorMessage($"SQL: {ex.Sql}");
            errorRes.AddErrorMessage($"Params: {JsonConvert.SerializeObject(ex.Parameters)}");
            return ApiErrorResult(errorRes);
        }
        catch (Exception ex)
        {
            var errorRes = new APIResponseModel<IEnumerable<dynamic>>(null);
            errorRes.AddErrorMessage($"Error retrieving records: {ex.Message}");
            return ApiErrorResult(errorRes);
        }
    }

    [HttpGet("get-paginated/{tableName}")]
    public async Task<IActionResult> GetPaginated([FromRoute] string tableName)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(tableName))
            {
                var errorRes = new APIResponseModel<PagedList<dynamic>>(null);
                errorRes.AddErrorMessage("Table name is required");
                return ApiErrorResult(errorRes);
            }

            var request = CreateDataListerRequest(tableName);
            var result = await _repository.GetGridDataAsync(request);
            var res = new APIResponseModel<PagedList<dynamic>>(result);
            res.OK();
            return ApiResult(res);
        }
        catch (SqlExecutionException ex)
        {
            var errorRes = new APIResponseModel<PagedList<dynamic>>(null);
            errorRes.AddErrorMessage($"SQL Error: {ex.Message}");
            errorRes.AddErrorMessage($"SQL: {ex.Sql}");
            errorRes.AddErrorMessage($"Params: {JsonConvert.SerializeObject(ex.Parameters)}");
            return ApiErrorResult(errorRes);
        }
        catch (Exception ex)
        {
            var errorRes = new APIResponseModel<PagedList<dynamic>>(null);
            errorRes.AddErrorMessage($"Error retrieving paginated data: {ex.Message}");
            return ApiErrorResult(errorRes);
        }
    }

    [HttpGet("get-dropdown/{tableName}/{displayColumn}")]
    public async Task<IActionResult> GetDropdown(string tableName, string displayColumn)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(tableName))
            {
                var errorRes = new APIResponseModel<IEnumerable<QueryBuilderDropdownItem>>(null);
                errorRes.AddErrorMessage("Table name is required");
                return ApiErrorResult(errorRes);
            }

            if (string.IsNullOrWhiteSpace(displayColumn))
            {
                var errorRes = new APIResponseModel<IEnumerable<QueryBuilderDropdownItem>>(null);
                errorRes.AddErrorMessage("Display column is required");
                return ApiErrorResult(errorRes);
            }

            var request = CreateDropdownListerRequest(tableName, displayColumn);
            var result = await _repository.GetDropdownDataAsync(request);
            var res = new APIResponseModel<IEnumerable<QueryBuilderDropdownItem>>(result);
            res.OK();
            return ApiResult(res);
        }
        catch (SqlExecutionException ex)
        {
            var errorRes = new APIResponseModel<IEnumerable<QueryBuilderDropdownItem>>(null);
            errorRes.AddErrorMessage($"SQL Error: {ex.Message}");
            errorRes.AddErrorMessage($"SQL: {ex.Sql}");
            errorRes.AddErrorMessage($"Params: {JsonConvert.SerializeObject(ex.Parameters)}");
            return ApiErrorResult(errorRes);
        }
        catch (Exception ex)
        {
            var errorRes = new APIResponseModel<IEnumerable<QueryBuilderDropdownItem>>(null);
            errorRes.AddErrorMessage($"Error retrieving dropdown data: {ex.Message}");
            return ApiErrorResult(errorRes);
        }
    }




    #endregion

    #region Helper Methods

    private QueryBuilderDataListerRequest CreateDataListerRequest(string tableName)
    {
        var paginationParams = GetQueryBuilderPaginationParameters();

        return new QueryBuilderDataListerRequest
        {
            TableName = tableName,
            PageNumber = paginationParams.PageNumber,
            PageSize = paginationParams.PageSize,
            Sort = paginationParams.SortColumn,
            SortDir = paginationParams.SortDirection,
            Filters = paginationParams.Filters,
            Joins = paginationParams.Joins,
            SelectColumns = paginationParams.SelectColumns
        };
    }

    private QueryBuilderDropdownListerRequest CreateDropdownListerRequest(string tableName, string displayColumn)
    {
        var paginationParams = GetQueryBuilderPaginationParameters();

        return new QueryBuilderDropdownListerRequest
        {
            TableName = tableName,
            ColumnNameToDisplay = displayColumn,
            PageNumber = paginationParams.PageNumber,
            PageSize = paginationParams.PageSize,
            Sort = paginationParams.SortColumn,
            SortDir = paginationParams.SortDirection,
            Filters = paginationParams.Filters,
            Joins = paginationParams.Joins,
            SelectColumns = paginationParams.SelectColumns
        };
    }

    private QueryBuilderPaginationParameters GetQueryBuilderPaginationParameters()
    {
        var paginationParams = new QueryBuilderPaginationParameters();

        if (Request.Headers.ContainsKey("X-Page-Number") &&
            int.TryParse(Request.Headers["X-Page-Number"].ToString(), out int pageNumber))
        {
            paginationParams.PageNumber = pageNumber;
        }

        if (Request.Headers.ContainsKey("X-Page-Size") &&
            int.TryParse(Request.Headers["X-Page-Size"].ToString(), out int pageSize))
        {
            paginationParams.PageSize = pageSize;
        }

        if (Request.Headers.ContainsKey("X-Sort-Column"))
        {
            paginationParams.SortColumn = Request.Headers["X-Sort-Column"].ToString();
        }

        if (Request.Headers.ContainsKey("X-Sort-Direction"))
        {
            paginationParams.SortDirection = Request.Headers["X-Sort-Direction"].ToString();
        }

        if (Request.Headers.ContainsKey("X-Filters"))
        {
            try
            {
                paginationParams.Filters = JsonConvert.DeserializeObject<List<QueryBuilderPageFilterModel>>(
                    Request.Headers["X-Filters"].ToString());
            }
            catch (JsonException)
            {
                paginationParams.Filters = new List<QueryBuilderPageFilterModel>();
            }
        }

        if (Request.Headers.ContainsKey("X-Joins"))
        {
            try
            {
                paginationParams.Joins = JsonConvert.DeserializeObject<List<QueryBuilderTableJoinModel>>(
                    Request.Headers["X-Joins"].ToString());
            }
            catch (JsonException)
            {
                paginationParams.Joins = new List<QueryBuilderTableJoinModel>();
            }
        }

        if (Request.Headers.ContainsKey("X-Select-Columns"))
        {
            paginationParams.SelectColumns = Request.Headers["X-Select-Columns"].ToString();
        }

        return paginationParams;
    }

    #endregion









    // Updated Models for reporting with unified SelectColumn model

  

}

