<#-- Under every sign-in page: whose page this is, and the way back to the site. A login form with no way back to its
     site and nothing saying whose it is reads as a phishing page to browsers' safe-browsing checks.
     The links are relative to the site, which passes these pages on at its own address (SignInThroughWebApp). Run
     locally, where they are at Keycloak's own, the AppHost gives the site's address (TT_SITE_URL, theme.properties). -->
<#macro content>
<#assign site = (properties.ttSiteUrl!"")?remove_ending("/")>
<nav class="tt-login-footer" aria-label="${realm.displayName!'Rabbit Ears'}">
    <p>${msg("ttLoginFooterAbout", realm.displayName!'Rabbit Ears')}</p>
    <a href="${site}/">${msg("ttLoginFooterHome", realm.displayName!'Rabbit Ears')}</a>
    <a href="${site}/privacy">${msg("ttLoginFooterPrivacy")}</a>
    <a href="${site}/terms">${msg("ttLoginFooterTerms")}</a>
</nav>
</#macro>
