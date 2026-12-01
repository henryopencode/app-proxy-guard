// Apply to every Clash Party subscription. Only Antigravity uses this route.
function main(config) {
  const proxy = "Antigravity 专用 TUN";
  const executable = "^/Applications/Antigravity[.]app/Contents/";
  const udp = "AND,((NETWORK,UDP),(PROCESS-PATH-REGEX," + executable + ")),REJECT";
  const tcp = "PROCESS-PATH-REGEX," + executable + "," + proxy;
  config.proxies = (config.proxies || []).filter(item => item.name !== proxy);
  config.proxies.push({name: proxy, type: "http", server: "198.19.248.100", port: 17894});
  config.rules = [udp, tcp].concat((config.rules || []).filter(item => item !== udp && item !== tcp));
  return config;
}
