mock_provider "cloudflare" {
  mock_data "cloudflare_zone" {
    defaults = {
      name    = "synthetic.example"
      type    = "full"
      account = { id = "11111111111111111111111111111111" }
    }
  }
}
run "zone" {
  command = plan
  variables {
    account_id = "11111111111111111111111111111111"
    zone_id    = "22222222222222222222222222222222"
    domain     = "synthetic.example"
  }
  assert {
    condition     = data.cloudflare_zone.site.type == "full" && data.cloudflare_zone.site.name == "synthetic.example"
    error_message = "The intended registration needs a full authoritative DNS zone."
  }
}
