using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace cliqx.auth.api.Dtos
{
    public class TokenDto
    {
        public string AccessToken { get; set; }
        public string RefreshToken { get; set; }
        /// <summary>0130: chave da sessão para a API principal (só na resposta do refresh).</summary>
        public string? ApiKey { get; set; }
        public DateTimeOffset? ApiKeyExpiresAt { get; set; }
    }
}