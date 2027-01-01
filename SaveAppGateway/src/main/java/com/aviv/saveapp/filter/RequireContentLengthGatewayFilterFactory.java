package com.aviv.saveapp.filter;

import org.springframework.cloud.gateway.filter.GatewayFilter;
import org.springframework.cloud.gateway.filter.factory.AbstractGatewayFilterFactory;
import org.springframework.http.HttpMethod;
import org.springframework.http.HttpStatus;
import org.springframework.stereotype.Component;

/**
 * Refuses a PUT without Content-Length (411). The RequestSize filter checks only that header,
 * so a chunked body of any size would pass it.
 */
@Component
public class RequireContentLengthGatewayFilterFactory extends AbstractGatewayFilterFactory<Object> {

    @Override
    public GatewayFilter apply(Object config) {
        return (exchange, chain) -> {
            var request = exchange.getRequest();
            if (request.getMethod() == HttpMethod.PUT && request.getHeaders().getContentLength() < 0) {
                exchange.getResponse().setStatusCode(HttpStatus.LENGTH_REQUIRED);
                return exchange.getResponse().setComplete();
            }
            return chain.filter(exchange);
        };
    }
}
