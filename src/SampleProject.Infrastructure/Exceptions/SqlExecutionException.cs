using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SampleProject.Infrastructure.Exceptions
{
    public class SqlExecutionException : Exception
    {
        public string Sql { get; }
        public object Parameters { get; }

        public SqlExecutionException(string sql, object parameters, Exception innerException)
            : base(innerException.Message, innerException)
        {
            Sql = sql;
            Parameters = parameters;
        }
    }
}
